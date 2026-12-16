using Dapper;
using HelpDeskAPI.DAO.Interface;
using HelpDeskAPI.Models;
using HelpDeskAPI.Services;
using Microsoft.Data.SqlClient;
using System;
using System.Data;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace HelpDeskAPI.DAO.Repository
{
    public class AuthRepository : IAuth
    {
        private static readonly SemaphoreSlim _semaforoVpn = new(1, 1);

        public async Task<AuthErpResponse> AutenticarErp(AuthErpRequest request, string? ipCliente = null)
        {
            try
            {
                string gatewayConn = Environment.GetEnvironmentVariable("DB_CONN_GATEWAY")
                                     ?? throw new InvalidOperationException("Variável DB_CONN_GATEWAY não configurada.");
                string crmConn = Environment.GetEnvironmentVariable("DB_CONN_CRM")
                                 ?? throw new InvalidOperationException("Variável DB_CONN_CRM não configurada.");

                string nmBanco = request.NomeBanco.Trim();
                string loginOperador = request.LoginOperador.Trim();
                string senhaOperador = request.SenhaOperador.Trim();
                string hashTerminal = request.HashTerminal?.Trim() ?? string.Empty;
                string serialLegado = request.SerialLegado?.Trim() ?? string.Empty;

                string loginSqlBanco = string.Empty;
                string senhaSqlBanco = string.Empty;
                string chaveDados = string.Empty;
                byte tipoAcesso = 0; // 0 = Legado (33208), 1 = IP Fixo (33210), 2 = VPN WireGuard (10.83.119.30,33210)

                // 1. Busca no DB_Auth as credenciais isoladas, ChaveDados e TipoAcesso
                using (var connAuth = new SqlConnection(gatewayConn))
                using (var cmd = new SqlCommand("dbo.sp_ObterCredenciais", connAuth))
                {
                    cmd.CommandType = CommandType.StoredProcedure;
                    cmd.Parameters.Add("@NomeBanco", SqlDbType.NVarChar, 128).Value = nmBanco;

                    await connAuth.OpenAsync();
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (!await reader.ReadAsync())
                        throw new UnauthorizedAccessException("Banco de dados não autorizado ou inativo.");

                    loginSqlBanco = reader["LoginSQL"].ToString()!;
                    senhaSqlBanco = reader["SenhaSQL"].ToString()!;
                    chaveDados = reader["ChaveDados"]?.ToString() ?? string.Empty;

                    // Lê TipoAcesso se existir na procedure, ou usa usaVPN como fallback
                    if (HasColumn(reader, "TipoAcesso") && reader["TipoAcesso"] != DBNull.Value)
                        tipoAcesso = Convert.ToByte(reader["TipoAcesso"]);
                    else if (HasColumn(reader, "usaVPN") && reader["usaVPN"] != DBNull.Value && Convert.ToBoolean(reader["usaVPN"]))
                        tipoAcesso = 2;
                }

                // Define o endereço interno (para a API validar o usuário) e o externo (para o ERP conectar)
                bool estaNoNovoContainer = (tipoAcesso == 1 || tipoAcesso == 2);
                string dataSourceInternoApi = estaNoNovoContainer ? "10.83.119.30,33210" : "10.60.123.10,33208";
                string servidorRetornoErp = tipoAcesso switch
                {
                    1 => "api.lbsystemsoftware.com.br,33210",
                    2 => "10.83.119.30,33210",
                    _ => "api.lbsystemsoftware.com.br,33208"
                };

                // MODO DEBUG (Desenvolvimento): Valida apenas o terminal de desenvolvimento no CRM
                // e devolve SOMENTE a ChaveDados, sem expor LoginSQL, SenhaSQL ou VPN de produção
                if (request.ModoDebug)
                {
                    if (string.IsNullOrWhiteSpace(hashTerminal) && string.IsNullOrWhiteSpace(serialLegado))
                        throw new UnauthorizedAccessException("Identificador de hardware obrigatório em modo Debug.");

                    using var connCrm = new SqlConnection(crmConn);
                    await connCrm.OpenAsync();

                    int terminalDevAutorizado = await connCrm.QueryFirstOrDefaultAsync<int>(@"
                SELECT COUNT(1)
                FROM TB_TERMINAL_SUPORTE ts
                INNER JOIN TB_OPERADOR op ON ts.IDOPERADOR = op.IDOPERADOR
                WHERE ISNULL(ts.ST_Registro, 'A') = 'A'
                  AND ISNULL(op.INATIVO, 0) = 0
                  AND (
                      (@Hash <> '' AND LTRIM(RTRIM(ts.Chave_Acesso)) = @Hash)
                      OR
                      (@Serial <> '' AND LTRIM(RTRIM(ts.Chave_Acesso)) = @Serial)
                  )",
                        new
                        {
                            Hash = hashTerminal,
                            Serial = serialLegado
                        });

                    if (terminalDevAutorizado == 0)
                        throw new UnauthorizedAccessException("Terminal de desenvolvimento não homologado no CRM.");

                    return new AuthErpResponse
                    {
                        LoginSQL = string.Empty,
                        SenhaSQL = string.Empty,
                        ChaveDados = chaveDados,
                        EhSuporte = true,
                        UsaVPN = false,
                        ServidorSQL = string.Empty,
                        ConfiguracaoVpn = string.Empty
                    };
                }


                // 2. Verifica PRIMEIRO se é um técnico homologado do Suporte no CRM (TB_TERMINAL_SUPORTE + TB_OPERADOR)
                bool ehSuporteAutorizado = false;
                if (!string.IsNullOrWhiteSpace(hashTerminal) || !string.IsNullOrWhiteSpace(serialLegado))
                {
                    using var connCrm = new SqlConnection(crmConn);
                    await connCrm.OpenAsync();

                    var dadosSuporte = await connCrm.QueryFirstOrDefaultAsync<(int IdOperador, int IdTerminal)?>(@"
                SELECT TOP 1 
                    op.IDOPERADOR AS IdOperador,
                    ts.ID_Terminal AS IdTerminal
                FROM TB_TERMINAL_SUPORTE ts
                INNER JOIN TB_OPERADOR op 
                    ON ts.IDOPERADOR = op.IDOPERADOR
                WHERE ISNULL(ts.ST_Registro, 'A') = 'A'
                  AND ISNULL(op.INATIVO, 0) = 0
                  AND (UPPER(LTRIM(RTRIM(op.EMAIL))) = UPPER(@Login) OR UPPER(LTRIM(RTRIM(op.NOMEOPERADOR))) = UPPER(@Login))
                  AND op.SENHA COLLATE Latin1_General_CS_AS = @Senha
                  AND (
                      (@Hash <> '' AND LTRIM(RTRIM(ts.Chave_Acesso)) = @Hash)
                      OR
                      (@Serial <> '' AND LTRIM(RTRIM(ts.Chave_Acesso)) = @Serial)
                  )",
                        new
                        {
                            Hash = hashTerminal,
                            Serial = serialLegado,
                            Login = loginOperador,
                            Senha = senhaOperador
                        });

                    if (dadosSuporte != null && dadosSuporte.Value.IdOperador > 0)
                    {
                        ehSuporteAutorizado = true;

                        await connCrm.ExecuteAsync(@"
                    INSERT INTO TB_LOG_ACESSOSUPORTE (IDOPERADOR, ID_Terminal, NMBanco, IP_Origem, DT_Acesso)
                    VALUES (@IdOperador, @IdTerminal, @Banco, @Ip, GETDATE())",
                            new
                            {
                                dadosSuporte.Value.IdOperador,
                                dadosSuporte.Value.IdTerminal,
                                Banco = nmBanco,
                                Ip = ipCliente
                            });
                    }
                }

                // 3. Se NÃO for suporte homologado, valida como Cliente (apontando para o servidor correto do cliente!)
                if (!ehSuporteAutorizado)
                {
                    string connCliente = $"Data Source={dataSourceInternoApi};Initial Catalog={nmBanco};" +
                                         $"User ID={loginSqlBanco};Password={senhaSqlBanco};" +
                                         $"Persist Security Info=False;Encrypt=True;TrustServerCertificate=True;";

                    using var connDb = new SqlConnection(connCliente);
                    await connDb.OpenAsync();

                    int usuarioValido = await connDb.QueryFirstOrDefaultAsync<int>(@"
                SELECT COUNT(1) 
                FROM TB_DIV_Usuario 
                WHERE Login = @Login 
                  AND Senha COLLATE Latin1_General_CS_AS = @Senha 
                  AND ISNULL(ST_Registro, 'A') <> 'C'",
                        new
                        {
                            Login = loginOperador,
                            Senha = senhaOperador
                        });

                    if (usuarioValido == 0)
                        throw new UnauthorizedAccessException("Usuário ou senha do ERP inválidos.");

                    if (!string.IsNullOrWhiteSpace(hashTerminal) || !string.IsNullOrWhiteSpace(serialLegado))
                    {
                        int terminalClienteValido = await connDb.QueryFirstOrDefaultAsync<int>(@"
                    SELECT COUNT(1)
                    FROM TB_DIV_Terminal t
                    INNER JOIN TB_DIV_Usuario_X_Terminal ut 
                        ON t.CD_Terminal = ut.CD_Terminal
                    WHERE ISNULL(t.ST_Registro, 'A') <> 'C'
                      AND UPPER(LTRIM(RTRIM(ut.Login))) = UPPER(@Login)
                      AND (
                          (@Hash <> '' AND LTRIM(RTRIM(t.HwidHash)) = @Hash)
                          OR
                          (@Serial <> '' AND LTRIM(RTRIM(t.NR_Serial)) = @Serial)
                      )",
                            new
                            {
                                Hash = hashTerminal,
                                Serial = serialLegado,
                                Login = loginOperador
                            });

                        if (terminalClienteValido == 0)
                            throw new UnauthorizedAccessException("Terminal não autorizado ou não vinculado a este usuário.");
                    }
                }

                // 4. Se o cliente usa VPN (TipoAcesso == 2), provisiona ou recupera a chave exclusiva do terminal
                string configuracaoVpn = string.Empty;
                if (tipoAcesso == 2)
                {
                    string identificadorMaquina = !string.IsNullOrWhiteSpace(hashTerminal) ? hashTerminal : serialLegado;
                    if (string.IsNullOrWhiteSpace(identificadorMaquina))
                        throw new UnauthorizedAccessException("Identificador de hardware obrigatório para conexão via VPN.");

                    using var connAuthVpn = new SqlConnection(gatewayConn);
                    await connAuthVpn.OpenAsync();
                    configuracaoVpn = await ObterOuProvisionarVpnAsync(connAuthVpn, nmBanco, identificadorMaquina);
                }

                return new AuthErpResponse
                {
                    LoginSQL = loginSqlBanco,
                    SenhaSQL = senhaSqlBanco,
                    ChaveDados = chaveDados,
                    EhSuporte = ehSuporteAutorizado,
                    UsaVPN = (tipoAcesso == 2),
                    ServidorSQL = servidorRetornoErp,
                    ConfiguracaoVpn = configuracaoVpn
                };
            }
            catch (UnauthorizedAccessException ex)
            {
                Console.Error.WriteLine($"[ERRO AUTH] {ex}");
                throw;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[ERRO AUTH] {ex}");
                throw new Exception("Erro interno ao validar autenticação.");
            }
        }

        private static bool HasColumn(IDataRecord reader, string columnName)
        {
            for (int i = 0; i < reader.FieldCount; i++)
            {
                if (reader.GetName(i).Equals(columnName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private async Task<string> ObterOuProvisionarVpnAsync(SqlConnection connAuth, string nomeBanco, string hwidHash)
        {
            string? confExistente = await connAuth.QueryFirstOrDefaultAsync<string>(
                "dbo.sp_ObterTerminalVPN",
                new { NomeBanco = nomeBanco, HwidHash = hwidHash },
                commandType: CommandType.StoredProcedure);

            if (!string.IsNullOrWhiteSpace(confExistente))
                return confExistente;

            await _semaforoVpn.WaitAsync();
            try
            {
                confExistente = await connAuth.QueryFirstOrDefaultAsync<string>(
                    "dbo.sp_ObterTerminalVPN",
                    new { NomeBanco = nomeBanco, HwidHash = hwidHash },
                    commandType: CommandType.StoredProcedure);

                if (!string.IsNullOrWhiteSpace(confExistente))
                    return confExistente;

                int offset = await connAuth.ExecuteScalarAsync<int>(
                    "dbo.sp_ProximoIdTerminalVPN",
                    commandType: CommandType.StoredProcedure);

                int terceiroOcteto = offset / 254;
                int quartoOcteto = (offset % 254) + 1;
                string novoIpVpn = $"10.100.{terceiroOcteto}.{quartoOcteto}";

                var (publicKey, novaConf) = WireGuardProvisioner.GerarERegistrarTerminal(novoIpVpn);

                await connAuth.ExecuteAsync(
                    "dbo.sp_SalvarTerminalVPN",
                    new
                    {
                        NomeBanco = nomeBanco,
                        HwidHash = hwidHash,
                        IpVpn = novoIpVpn,
                        PublicKey = publicKey,
                        ConfiguracaoConf = novaConf
                    },
                    commandType: CommandType.StoredProcedure);

                return novaConf;
            }
            finally
            {
                _semaforoVpn.Release();
            }
        }

        public async Task LiberarIpTemporarioAsync(IPAddress? remoteIp, string? nomeBanco = null, string? loginOperador = null)
        {
            try
            {
                if (remoteIp == null)
                    return;

                if (remoteIp.IsIPv4MappedToIPv6)
                    remoteIp = remoteIp.MapToIPv4();

                string ipSeguro = remoteIp.ToString();

                if (IPAddress.IsLoopback(remoteIp) || !IPAddress.TryParse(ipSeguro, out _))
                    return;

                string infoRaw = $"{nomeBanco?.Trim()}|{loginOperador?.Trim()}";
                string comentario = System.Text.RegularExpressions.Regex.Replace(infoRaw, @"[^a-zA-Z0-9_|.-]", "");
                if (comentario.Length > 64)
                    comentario = comentario.Substring(0, 64);

                var psi = new ProcessStartInfo
                {
                    FileName = "/usr/bin/sudo",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                psi.ArgumentList.Add("/usr/sbin/ipset");
                psi.ArgumentList.Add("add");
                psi.ArgumentList.Add("clientes_ativos");
                psi.ArgumentList.Add(ipSeguro);
                psi.ArgumentList.Add("timeout");
                psi.ArgumentList.Add("43200");

                if (!string.IsNullOrWhiteSpace(comentario) && comentario != "|")
                {
                    psi.ArgumentList.Add("comment");
                    psi.ArgumentList.Add(comentario);
                }

                psi.ArgumentList.Add("-exist");

                using var process = Process.Start(psi);
                if (process != null)
                    await process.WaitForExitAsync();
            }
            catch
            {
                // Silencia falhas pontuais para não interromper a autenticação do usuário
            }
        }

        public async Task<AuthErpResponse> AutenticarPrinter(AuthPrinterRequest request)
        {
            string crmConn = Environment.GetEnvironmentVariable("DB_CONN_CRM")
                             ?? throw new InvalidOperationException("DB_CONN_CRM não configurado.");
            string gatewayConn = Environment.GetEnvironmentVariable("DB_CONN_GATEWAY")
                                 ?? throw new InvalidOperationException("DB_CONN_GATEWAY não configurado.");

            string nmBanco = request.NomeBanco.Trim();
            string cnpjLimpo = new(request.Cnpj.Where(char.IsDigit).ToArray());

            // 1. Valida no CRM se o CNPJ pertence realmente a esse banco e está ativo
            using (var connCrm = new SqlConnection(crmConn))
            {
                await connCrm.OpenAsync();
                int clienteValido = await connCrm.QueryFirstOrDefaultAsync<int>(@"
                                    SELECT COUNT(1) 
                                    FROM TB_CLIENTE 
                                    WHERE UPPER(LTRIM(RTRIM(NMBANCO))) = UPPER(@Banco)
                                      AND dbo.FVALIDA_NUMEROS(NRDOC) = @CNPJ
                                      AND ISNULL(INATIVO, 0) <> 1",
                    new { Banco = nmBanco, CNPJ = cnpjLimpo });

                if (clienteValido == 0)
                    throw new UnauthorizedAccessException("CNPJ ou banco não autorizado.");
            }

            // 2. Busca no DB_Auth as credenciais isoladas desse banco
            using (var connAuth = new SqlConnection(gatewayConn))
            using (var cmd = new SqlCommand("dbo.sp_ObterCredenciais", connAuth))
            {
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.Parameters.Add("@NomeBanco", SqlDbType.NVarChar, 128).Value = nmBanco;

                await connAuth.OpenAsync();
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    if (!await reader.ReadAsync())
                        throw new UnauthorizedAccessException("Credenciais do banco não encontradas.");

                    return new AuthErpResponse
                    {
                        LoginSQL = reader["LoginSQL"].ToString()!,
                        SenhaSQL = reader["SenhaSQL"].ToString()!
                    };
                }
            }
        }

    }
}
