using HelpDeskAPI.Controllers;
using HelpDeskAPI.DAO.Interface;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using HelpDeskAPI.DAO.Repository;
using HelpDeskAPI.Models;
using Microsoft.Data.SqlClient;

var db = "LBTesteAuth_" + Guid.NewGuid().ToString("N");
const string baseSql = "Server=localhost;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Pooling=false;Connect Timeout=5;";
var cs = baseSql + "Database=" + db;
foreach (var nome in new[] {"GATEWAY","CRM","LBSYSTEM","LBSYSTEMBRASIL"})
    Environment.SetEnvironmentVariable("DB_CONN_" + nome, cs);
using var admin = new SqlConnection(baseSql + "Database=master");
await admin.OpenAsync();
await admin.ExecuteAsync($"CREATE DATABASE [{db}]");
try
{
    using var sql = new SqlConnection(cs);
    await sql.ExecuteAsync("""
        CREATE TABLE TB_OPERADOR(IDOPERADOR int, EMAIL varchar(128), NOMEOPERADOR varchar(50), SENHA varchar(50), INATIVO bit);
        INSERT TB_OPERADOR VALUES(1,'tec@teste.local','tecnico','Senha',0);
        CREATE TABLE TB_TERMINAL_SUPORTE(IDOPERADOR int, ID_Terminal int, ST_Registro char(1), Chave_Acesso varchar(64));
        INSERT TB_TERMINAL_SUPORTE VALUES(1,7,'A','dev');
        CREATE TABLE TB_LOG_ACESSOSUPORTE(IDOPERADOR int, ID_Terminal int, NMBanco varchar(128), IP_Origem varchar(50), DT_Acesso datetime);
        CREATE TABLE TB_DIV_Usuario(Login varchar(20), Senha varchar(20), ST_Registro char(1));
        INSERT TB_DIV_Usuario VALUES('ana','Senha','A');
        CREATE TABLE TB_DIV_Terminal(CD_Terminal char(3), ST_Registro char(1), HwidHash varchar(64), NR_Serial varchar(10));
        INSERT TB_DIV_Terminal VALUES('001','A','pc',NULL);
        CREATE TABLE TB_DIV_Usuario_X_Terminal(CD_Terminal char(3),Login varchar(20));
        INSERT TB_DIV_Usuario_X_Terminal VALUES('001','ana');
        CREATE TABLE TB_CLIENTE(NMBANCO varchar(128), NRDOC varchar(20), IDPARCEIRO int, INATIVO bit);
        INSERT TB_CLIENTE VALUES('3','123',1,0);
        CREATE TABLE TB_PARCEIRO(IDPARCEIRO int, NRDOC varchar(20));
        INSERT TB_PARCEIRO VALUES(1,'456');
        CREATE TABLE vtb_fin_parcela(cd_clifor int, cd_empresa int, nr_lancto int, st_registro char(1), dt_vencto datetime);
        CREATE TABLE vtb_fin_clifor(cd_clifor int,nr_cpf varchar(20),nr_cgc varchar(20),tp_pessoa char(1));
        CREATE TABLE tb_fin_duplicata(cd_empresa int,nr_lancto int,st_registro char(1));
        """);
    await sql.ExecuteAsync("""
        CREATE PROCEDURE dbo.sp_ObterCredenciais @NomeBanco nvarchar(128) AS
        SELECT 'sqlTeste' LoginSQL,'teste;com=sep' SenhaSQL,'chaveTeste' ChaveDados,
        TRY_CONVERT(tinyint,@NomeBanco) TipoAcesso, CAST(CASE WHEN @NomeBanco='vpnAntiga' THEN 1 ELSE 0 END AS bit) usaVPN
        """);
    await sql.ExecuteAsync("CREATE PROCEDURE dbo.sp_ObterTerminalVPN @NomeBanco nvarchar(128),@HwidHash varchar(64) AS SELECT 'simulada'");
    await sql.ExecuteAsync("""
        CREATE PROCEDURE dbo.LB_ValidarLicencaLocal @Banco nvarchar(128),@Identificador binary(32) AS
        SELECT CAST(CASE WHEN @Identificador=HASHBYTES('SHA2_256',CONVERT(binary(32),REPLICATE('A',64),2)) THEN 1 ELSE 0 END AS bit)
        """);
    var repo = new TesteRepo(cs);
    Task<AuthErpResponse> Login(AuthErpRequest req) => repo.AutenticarErpV2(req,"127.0.0.1");
    async Task Negar(AuthErpRequest req)
    {
        try { await Login(req); }
        catch (UnauthorizedAccessException) { return; }
        throw new Exception("Acesso indevido " + req.NomeBanco);
    }
    void Verificar(bool ok, string caso)
    {
        if (!ok) throw new Exception(caso);
        Console.WriteLine("OK " + caso);
    }
    foreach (var banco in new[]{"0","legado","1","2","vpnAntiga"})
    {
        bool vpn = banco is "2" or "vpnAntiga";
        var destino = vpn ? "10.83.119.30,33210" : "api.lbsystemsoftware.com.br," + (banco=="1"?"33210":"33208");
        var req = new AuthErpRequest {NomeBanco=banco,LoginOperador="ana",SenhaOperador="Senha",HashTerminal="pc"};
        var r = await Login(req);
        Verificar(!r.EhSuporte && r.ServidorSQL==destino && r.UsaVPN==vpn &&
            r.ConfiguracaoVpn==(vpn?"simulada":"") && repo.Destino==(banco is "0" or "legado"?"10.60.123.10,33208":"10.83.119.30,33210"), banco);
        req.AcessoSuporte=true;
        await Negar(req);
        req.AcessoSuporte=false;
        req.LoginOperador="tecnico";
        req.HashTerminal="dev";
        r = await Login(req);
        Verificar(r.EhSuporte && r.ServidorSQL==destino && r.UsaVPN==vpn, "suporte " + banco);
    }
    var local = new AuthErpRequest {NomeBanco="3",ModoDebug=true,HashTerminal="dev"};
    var resp = await Login(local);
    Verificar(resp.EhSuporte && !resp.BancoLocal && resp.ChaveDados=="chaveTeste" && resp.LoginSQL=="" && resp.SenhaSQL=="" && resp.ServidorSQL=="","debug");
    local.HashTerminal="pc";
    await Negar(local);
    local.ModoDebug=false;
    await Negar(local);
    local.BancoLocal=true;
    local.CodigoLicenca=new string('A',64);
    local.HashTerminal="";
    resp=await Login(local);
    Verificar(resp.BancoLocal && !resp.EhSuporte && resp.ChaveDados=="chaveTeste","local comum");
    async Task SemSuporte()
    {
        var resultado = await Login(local);
        Verificar(resultado.BancoLocal && !resultado.EhSuporte, "exige autenticação local");
    }
    local.LoginOperador="ana";
    local.SenhaOperador="Senha";
    local.HashTerminal="pc";
    await SemSuporte();
    local.LoginOperador="tec@teste.local";
    local.SenhaOperador="Senha";
    local.HashTerminal="pc";
    await SemSuporte();
    local.HashTerminal="dev";
    resp=await Login(local);
    Verificar(resp.BancoLocal && resp.EhSuporte && resp.ServidorSQL=="" && resp.SenhaSQL=="" && resp.LoginSQL=="","suporte local");
    local.SenhaOperador="senha";
    await SemSuporte();
    local.SenhaOperador="Senha";
    local.CodigoLicenca=new string('B',64);
    await Negar(local);
    local.CodigoLicenca=new string('A',64);
    await sql.ExecuteAsync("UPDATE TB_OPERADOR SET INATIVO=1");
    await SemSuporte();
    await sql.ExecuteAsync("UPDATE TB_OPERADOR SET INATIVO=0; UPDATE TB_CLIENTE SET INATIVO=1");
    await Negar(local);
    Verificar(repo.Aberturas==5 && await sql.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM TB_LOG_ACESSOSUPORTE WHERE IDOPERADOR=1 AND ID_Terminal=7")==6,"auditoria e isolamento");

    // Exercita as rotas reais em loopback, sem alterar o firewall nem abrir uma VPN.
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Logging.ClearProviders();
    builder.Services.AddSingleton<IAuth>(repo);
    builder.Services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly);
    await using var app = builder.Build();
    app.MapControllers();
    await app.StartAsync();
    using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    const string v1 = "/api/Auth", v2 = "/api/Auth/v2";
    async Task Recusar(string rota, object pedido)
    {
        using var resultado = await http.PostAsJsonAsync(rota,pedido);
        Verificar(resultado.StatusCode == HttpStatusCode.Unauthorized, "recusa " + rota);
    }
    await sql.ExecuteAsync("UPDATE TB_DIV_Terminal SET NR_Serial='12345'; UPDATE TB_CLIENTE SET INATIVO=0");
    foreach (var banco in new[]{"0","legado","1","2","vpnAntiga"})
    {
        var antigo = new {nomeBanco=banco, loginOperador="ana", senhaOperador="Senha",
            hashTerminal="outro", serialLegado="12345", modoDebug=false};
        using var resposta = await http.PostAsJsonAsync(v1, antigo);
        resposta.EnsureSuccessStatusCode();
        var json = await resposta.Content.ReadFromJsonAsync<JsonElement>();
        bool vpn = banco is "2" or "vpnAntiga";
        var destino = vpn ? "10.83.119.30,33210" : "api.lbsystemsoftware.com.br," + (banco=="1"?"33210":"33208");
        Verificar(!json.TryGetProperty("bancoLocal", out _) && !json.GetProperty("ehSuporte").GetBoolean()
            && json.GetProperty("servidorSQL").GetString()==destino && json.GetProperty("usaVPN").GetBoolean()==vpn
            && json.GetProperty("loginSQL").GetString()=="sqlTeste" && json.GetProperty("senhaSQL").GetString()=="teste;com=sep"
            && json.GetProperty("chaveDados").GetString()=="chaveTeste", "contrato V1 " + banco);
        await Recusar(v2, antigo);
        foreach (var rota in new[]{v1,v2})
        {
            using var tecnico = await http.PostAsJsonAsync(rota, antigo with {loginOperador="tecnico", hashTerminal="dev"});
            tecnico.EnsureSuccessStatusCode();
            var dados = await tecnico.Content.ReadFromJsonAsync<AuthErpResponse>();
            Verificar(dados is {EhSuporte:true} && dados.ServidorSQL==destino && dados.UsaVPN==vpn, "suporte " + rota + " " + banco);
        }
    }
    using var modalidade = await http.PostAsJsonAsync("/api/Auth/Modalidade","3");
    Verificar(await modalidade.Content.ReadFromJsonAsync<bool>(), "modalidade");
    await Recusar(v1,local);
    using var suporteLocal = await http.PostAsJsonAsync(v2,local);
    Verificar(await suporteLocal.Content.ReadFromJsonAsync<AuthErpResponse>() is {BancoLocal:true,EhSuporte:true}
        && repo.Liberacoes==15, "V2 local sem liberar IP");
    var comum = new {nomeBanco="0",loginOperador="ana",senhaOperador="Senha",hashTerminal="pc"};
    using var ativo = await http.PostAsJsonAsync(v2,comum);
    ativo.EnsureSuccessStatusCode();
    await sql.ExecuteAsync("UPDATE TB_DIV_Terminal SET ST_Registro='P'");
    await Recusar(v1,comum);
    await Recusar(v2,comum);
    await sql.ExecuteAsync("UPDATE TB_DIV_Terminal SET ST_Registro='A'");
    await sql.ExecuteAsync("CREATE PROCEDURE dbo.LB_ValidarTerminalAcesso @Login varchar(255), @Hash varchar(128), @Serial varchar(35), @Nome nvarchar(255) AS SELECT 'P' Situacao,'002' Codigo");
    using var legado = await http.PostAsJsonAsync(v1,comum);
    legado.EnsureSuccessStatusCode();
    await Recusar(v2,comum);
    await Recusar(v1,comum with {hashTerminal=""});
    await app.StopAsync();
    Console.WriteLine("OK rotas e isolamento V1/V2");

}
finally
{
    await admin.ExecuteAsync($"DROP DATABASE [{db}]");
}

sealed class TesteRepo(string cs) : AuthRepository, IAuth
{
    public int Liberacoes;
    Task IAuth.LiberarIpTemporarioAsync(IPAddress? ip, string? nomeBanco, string? loginOperador)
    {
        Liberacoes++;
        return Task.CompletedTask;
    }

    public int Aberturas;
    public string? Destino;
    protected override SqlConnection CriarConexaoCliente(string conexao)
    {
        Aberturas++;
        Destino=new SqlConnectionStringBuilder(conexao).DataSource;
        return new SqlConnection(cs);
    }
}
