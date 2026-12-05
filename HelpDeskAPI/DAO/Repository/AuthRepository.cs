using Dapper;
using HelpDeskAPI.DAO.Interface;
using HelpDeskAPI.Models;
using Microsoft.Data.SqlClient;
using System;
using System.Data;
using System.Threading.Tasks;

namespace HelpDeskAPI.DAO.Repository
{
    public class AuthRepository : IAuth
    {
        public async Task<AuthErpResponse> AutenticarErp(AuthErpRequest request)
        {
            try
            {
                string gatewayConn = Environment.GetEnvironmentVariable("DB_CONN_GATEWAY")
                                     ?? throw new InvalidOperationException("Variável DB_CONN_GATEWAY não configurada.");

                string nmBanco = request.NomeBanco.Trim();
                AuthErpResponse response = new AuthErpResponse();
                string loginSqlBanco = string.Empty;
                string senhaSqlBanco = string.Empty;

                // 1. Busca no DB_Auth as credenciais isoladas do banco solicitado
                using (var connAuth = new SqlConnection(gatewayConn))
                using (var cmd = new SqlCommand("dbo.sp_ObterCredenciais", connAuth))
                {
                    cmd.CommandType = CommandType.StoredProcedure;
                    cmd.Parameters.Add("@NomeBanco", SqlDbType.NVarChar, 128).Value = nmBanco;

                    await connAuth.OpenAsync();
                    using var reader = await cmd.ExecuteReaderAsync();
                    if (!await reader.ReadAsync())
                        throw new Exception("Banco de dados não autorizado ou inativo.");

                    loginSqlBanco = reader["LoginSQL"].ToString()!;
                    senhaSqlBanco = reader["SenhaSQL"].ToString()!;
                }

                // 2. Conecta internamente no banco do cliente para validar o operador na TB_DIV_Usuario
                string connCliente = $"Data Source=10.60.123.10,33208;Initial Catalog={nmBanco};" +
                                     $"User ID={loginSqlBanco};Password={senhaSqlBanco};" +
                                     $"Persist Security Info=False;Encrypt=True;TrustServerCertificate=True;";

                using (var connDb = new SqlConnection(connCliente))
                {
                    await connDb.OpenAsync();

                    int usuarioValido = await connDb.QueryFirstOrDefaultAsync<int>(@"
                        SELECT COUNT(1) 
                        FROM TB_DIV_Usuario 
                        WHERE Login = @Login 
                          AND Senha COLLATE Latin1_General_CS_AS = @Senha 
                          AND ISNULL(ST_Registro, 'A') <> 'C'",
                        new
                        {
                            Login = request.LoginOperador.Trim(),
                            Senha = request.SenhaOperador.Trim()
                        });

                    if (usuarioValido == 0)
                        throw new Exception("Usuário ou senha do ERP inválidos.");
                }

                // 3. Operador validado! Devolve as credenciais isoladas na memória RAM do ERP
                return new AuthErpResponse
                {
                    LoginSQL = loginSqlBanco,
                    SenhaSQL = senhaSqlBanco
                };
            }
            catch
            {
                throw new Exception("Erro interno ao validar autenticação.");
            }
        }
    }
}
