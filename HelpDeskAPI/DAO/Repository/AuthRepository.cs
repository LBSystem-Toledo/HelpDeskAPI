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

        internal static (string Interno, string Erp) ServidoresNuvem(byte tipo) => tipo switch
        {
            0 => ("10.60.123.10,33208", "api.lbsystemsoftware.com.br,33208"),
            1 => ("10.83.119.30,33210", "api.lbsystemsoftware.com.br,33210"),
            2 => ("10.83.119.30,33210", "10.83.119.30,33210"),
            _ => throw new UnauthorizedAccessException("Modalidade incompatível com hospedagem.")
        };

        protected virtual SqlConnection CriarConexaoCliente(string conexao) => new SqlConnection(conexao);

        private static byte LerTipoAcesso(IDataRecord reader)
        {
            if (HasColumn(reader, "TipoAcesso") && reader["TipoAcesso"] != DBNull.Value)
            {
                byte tipo = Convert.ToByte(reader["TipoAcesso"]);
                if (tipo > 3) throw new UnauthorizedAccessException("Modalidade de conexão desconhecida.");
                return tipo;
            }
            return HasColumn(reader, "usaVPN") && reader["usaVPN"] != DBNull.Value &&
                Convert.ToBoolean(reader["usaVPN"]) ? (byte)2 : (byte)0;
        }

        public async Task<bool> BancoLocalAsync(string nomeBanco)
        {
            using var conexao = new SqlConnection(Environment.GetEnvironmentVariable("DB_CONN_GATEWAY"));
            using var comando = new SqlCommand("dbo.sp_ObterCredenciais", conexao);
            comando.CommandType = CommandType.StoredProcedure;
            comando.Parameters.Add("@NomeBanco", SqlDbType.NVarChar, 128).Value = nomeBanco;
            await conexao.OpenAsync();
            using var reader = await comando.ExecuteReaderAsync(CommandBehavior.SingleRow);
            if (!await reader.ReadAsync()) throw new UnauthorizedAccessException();
            return LerTipoAcesso(reader) == 3;
        }

        public Task<AuthErpResponse> AutenticarErp(AuthErpRequest request, string? ipCliente = null)
            => AutenticarAsync(request, ipCliente, legado: true);

        public Task<AuthErpResponse> AutenticarErpV2(AuthErpRequest request, string? ipCliente = null)
            => AutenticarAsync(request, ipCliente, legado: false);

        private async Task<AuthErpResponse> AutenticarAsync(AuthErpRequest request, string? ipCliente, bool legado)
        {
            try
            {
                string gatewayConn = Environment.GetEnvironmentVariable("DB_CONN_GATEWAY")
                                     ?? throw new InvalidOperationException("Variável DB_CONN_GATEWAY não configurada.");
                string crmConn = Environment.GetEnvironmentVariable("DB_CONN_CRM")
                                 ?? throw new InvalidOperationException("Variável DB_CONN_CRM não configurada.");

                string nmBanco = request.NomeBanco.Trim();
                if (nmBanco.Length > 128)
                    throw new UnauthorizedAccessException("Identificação de banco inválida.");
                string loginOperador = request.LoginOperador?.Trim() ?? string.Empty;
                string senhaOperador = request.SenhaOperador?.Trim() ?? string.Empty;
                string hashTerminal = request.HashTerminal?.Trim() ?? string.Empty;
                string serialLegado = request.SerialLegado?.Trim() ?? string.Empty;

                string loginSqlBanco = string.Empty;
                string senhaSqlBanco = string.Empty;
                string chaveDados = string.Empty;
                byte tipoAcesso = 0; // 0 = Legado (33208), 1 = IP Fixo (33210), 2 = VPN WireGuard, 3 = SQL local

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

                    chaveDados = reader["ChaveDados"]?.ToString() ?? string.Empty;

                    tipoAcesso = LerTipoAcesso(reader);
                    if (!request.ModoDebug && tipoAcesso != 3)
                    {
                        loginSqlBanco = reader["LoginSQL"].ToString()!;
                        senhaSqlBanco = reader["SenhaSQL"].ToString()!;
                    }
                }

                // MODO DEBUG (Desenvolvimento): Valida apenas o terminal de desenvolvimento no CRM
                // e devolve SOMENTE a ChaveDados, sem expor LoginSQL, SenhaSQL ou VPN de produção
                if (legado && (tipoAcesso == 3 || request.BancoLocal))
                    throw new UnauthorizedAccessException("Atualize o ERP para acessar o banco local.");

                if (request.ModoDebug)
                {
                    if (request.BancoLocal || request.AcessoSuporte || string.IsNullOrWhiteSpace(chaveDados))
                        throw new UnauthorizedAccessException("Configuração inválida para desenvolvimento.");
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


                if (tipoAcesso == 3 || request.BancoLocal)
                {
                    if (tipoAcesso != 3 || !request.BancoLocal || request.ModoDebug)
                        throw new UnauthorizedAccessException("A modalidade de conexão foi alterada. Tente novamente.");
                    if (string.IsNullOrWhiteSpace(chaveDados) ||
                        !await ValidarCodigoLicenca(gatewayConn, nmBanco, request.CodigoLicenca) ||
                        !await new HelpDeskDAO().LicencaLocalAutorizada(nmBanco))
                        throw new UnauthorizedAccessException("Licença local não autorizada. Confira o cadastro da empresa.");

                    bool suporteLocal = await ValidarSuporteAsync(crmConn, nmBanco,
                        loginOperador, senhaOperador, hashTerminal, serialLegado, ipCliente);
                    if (request.AcessoSuporte && !suporteLocal)
                        throw new UnauthorizedAccessException("Operador ou terminal de suporte não autorizado.");

                    return new AuthErpResponse
                    {
                        BancoLocal = true, EhSuporte = suporteLocal, ServidorSQL = string.Empty, ChaveDados = chaveDados
                    };
                }

                var (dataSourceInternoApi, servidorRetornoErp) = ServidoresNuvem(tipoAcesso);
                if (string.IsNullOrWhiteSpace(loginSqlBanco) || string.IsNullOrWhiteSpace(senhaSqlBanco))
                    throw new UnauthorizedAccessException("Conexão do banco hospedado não configurada.");

                // Na nuvem o suporte continua sendo reconhecido automaticamente.
                bool ehSuporteAutorizado = await ValidarSuporteAsync(crmConn, nmBanco, loginOperador,
                    senhaOperador, hashTerminal, serialLegado, ipCliente);
                if (request.AcessoSuporte && !ehSuporteAutorizado)
                    throw new UnauthorizedAccessException("Operador ou terminal de suporte não autorizado.");

                // 3. Se NÃO for suporte homologado, valida como Cliente (apontando para o servidor correto do cliente!)
                if (!ehSuporteAutorizado)
                {
                    var connCliente = new SqlConnectionStringBuilder
                    {
                        DataSource = dataSourceInternoApi, InitialCatalog = nmBanco,
                        UserID = loginSqlBanco, Password = senhaSqlBanco,
                        PersistSecurityInfo = false, Encrypt = true, TrustServerCertificate = true
                    }.ConnectionString;

                    using var connDb = CriarConexaoCliente(connCliente);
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

                    // Somente após validar o operador. O cadastro pendente não recebe credenciais nem VPN.
                    if (legado)
                        await ValidarTerminalLegado(connDb, loginOperador, hashTerminal, serialLegado);
                    else
                        await ValidarTerminalV2(connDb, loginOperador, hashTerminal, serialLegado, request.NomeTerminal);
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

        // V1: sem autocadastro e sem dependência da migração de terminais.
        private static async Task ValidarTerminalLegado(SqlConnection connDb, string loginOperador,
            string hashTerminal, string serialLegado)
        {
            if (hashTerminal.Length == 0 && serialLegado.Length == 0)
            {
                // O cliente legado podia omitir o identificador antes da migração.
                if (await connDb.ExecuteScalarAsync<int>("SELECT ISNULL(OBJECT_ID('dbo.LB_ValidarTerminalAcesso','P'),0)") == 0)
                    return;
                throw new UnauthorizedAccessException("Identificação do terminal obrigatória.");
            }

            int ativos = await connDb.ExecuteScalarAsync<int>(@"
                SELECT COUNT(1) FROM TB_DIV_Terminal t
                INNER JOIN TB_DIV_Usuario_X_Terminal ut ON t.CD_Terminal = ut.CD_Terminal
                WHERE ISNULL(t.ST_Registro, 'A') NOT IN ('C','P')
                  AND UPPER(LTRIM(RTRIM(ut.Login))) = UPPER(@Login)
                  AND ((@Hash <> '' AND LTRIM(RTRIM(t.HwidHash)) = @Hash)
                    OR (@Serial <> '' AND LTRIM(RTRIM(t.NR_Serial)) = @Serial))",
                new { Hash = hashTerminal, Serial = serialLegado, Login = loginOperador });
            if (ativos == 0)
                throw new UnauthorizedAccessException("Terminal não autorizado ou não vinculado a este usuário.");
        }

        private static async Task ValidarTerminalV2(SqlConnection connDb, string loginOperador,
            string hashTerminal, string serialLegado, string? nomeTerminal)
        {
            if (hashTerminal.Length > 64 || serialLegado.Length > 35 ||
                (hashTerminal.Length == 0 && serialLegado.Length == 0))
                throw new UnauthorizedAccessException("Identificação do terminal inválida.");

            var terminal = await connDb.QuerySingleAsync<(string Situacao, string Codigo)>(
                @"IF OBJECT_ID('dbo.LB_ValidarTerminalAcesso','P') IS NOT NULL
                      EXEC dbo.LB_ValidarTerminalAcesso @Login, @Hash, @Serial, @Nome;
                  ELSE
                      -- Bases ainda sem a migração só aceitam terminais ativos e vinculados.
                      SELECT CASE WHEN EXISTS (
                          SELECT 1 FROM dbo.TB_DIV_Terminal t
                          JOIN dbo.TB_DIV_Usuario_X_Terminal ut ON t.CD_Terminal = ut.CD_Terminal
                          WHERE ut.Login = @Login AND ISNULL(t.ST_Registro,'A') = 'A'
                            AND ((@Hash <> '' AND t.HwidHash = @Hash)
                              OR (@Serial <> '' AND t.NR_Serial = @Serial
                                  AND NULLIF(LTRIM(RTRIM(t.HwidHash)),'') IS NULL))
                      ) THEN 'A' ELSE 'N' END AS Situacao, '' AS Codigo;",
                new
                {
                    Login = loginOperador,
                    Hash = hashTerminal,
                    Serial = serialLegado,
                    Nome = nomeTerminal?.Trim()
                });

            if (terminal.Situacao == "P")
                throw new UnauthorizedAccessException(
                    $"Terminal {terminal.Codigo} PENDENTE. Solicite a liberação ao gestor e tente novamente.");
            if (terminal.Situacao != "A")
                throw new UnauthorizedAccessException("Terminal não autorizado ou não vinculado a este usuário.");
        }

        private static async Task<bool> ValidarSuporteAsync(string crmConn, string nmBanco,
            string loginOperador, string senhaOperador, string hashTerminal, string serialLegado, string? ipCliente)
        {
            if (string.IsNullOrWhiteSpace(loginOperador) || string.IsNullOrWhiteSpace(senhaOperador) ||
                (string.IsNullOrWhiteSpace(hashTerminal) && string.IsNullOrWhiteSpace(serialLegado)))
                return false;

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

            if (dadosSuporte == null || dadosSuporte.Value.IdOperador <= 0) return false;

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
            return true;
        }

        private static async Task<bool> ValidarCodigoLicenca(string gateway, string banco, string codigo)
        {
            // A licença identifica a empresa, sem cadastrar cada estação no gateway.
            if (codigo == null || codigo.Length != 64 || !codigo.All(Uri.IsHexDigit)) return false;
            var identificador = System.Security.Cryptography.SHA256.HashData(Convert.FromHexString(codigo));
            using var conexao = new SqlConnection(gateway);
            return await conexao.ExecuteScalarAsync<bool>("dbo.LB_ValidarLicencaLocal",
                new { Banco = banco, Identificador = identificador }, commandType: CommandType.StoredProcedure);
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
                if (nmBanco.Length > 128)
                    throw new UnauthorizedAccessException("Banco inválido.");
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    if (!await reader.ReadAsync())
                        throw new UnauthorizedAccessException("Credenciais do banco não encontradas.");

                    if (HasColumn(reader, "TipoAcesso") && reader["TipoAcesso"] != DBNull.Value &&
                        Convert.ToByte(reader["TipoAcesso"]) == 3)
                        throw new UnauthorizedAccessException("O acesso ao SQL local é configurado no ERP.");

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
