using HelpDeskAPI.DAO.Interface;
using HelpDeskAPI.Models;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace HelpDeskAPI.Controllers
{
    [Produces("application/json")]
    [Route("api/[controller]")]
    [ApiController]
    public class AuthController : ControllerBase
    {
        [HttpGet]
        public async Task<IActionResult> Get()
        {
            return Ok("AuthController is running.");
        }
        [HttpPost("Modalidade")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Modalidade([FromServices] IAuth auth, [FromBody] string banco)
        {
            if (string.IsNullOrWhiteSpace(banco) || banco.Length > 128) return BadRequest();
            try { return Ok(await auth.BancoLocalAsync(banco.Trim())); }
            catch (UnauthorizedAccessException) { return Unauthorized(); }
            catch (Exception) { return StatusCode(503); }
        }

        [HttpPost]
        public async Task<IActionResult> AutenticarErp([FromServices] IAuth auth, [FromBody] AuthErpRequest request)
        {
            try
            {
                if (request == null ||
                    string.IsNullOrWhiteSpace(request.NomeBanco) ||
                    string.IsNullOrWhiteSpace(request.LoginOperador) ||
                    string.IsNullOrWhiteSpace(request.SenhaOperador))
                    return Unauthorized("Dados de autenticação inválidos.");

                var ipCliente = ObterIpCliente();
                var response = await auth.AutenticarErp(request, ipCliente?.ToString());
                await auth.LiberarIpTemporarioAsync(ipCliente, request.NomeBanco, request.LoginOperador);

                return Ok(response);
            }
            catch (UnauthorizedAccessException ex) { Console.Error.WriteLine($"[ERRO AUTH] {ex}"); return Unauthorized(ex.Message); }
            catch (Exception ex) { Console.Error.WriteLine($"[ERRO AUTH] {ex}"); return StatusCode(500, "Erro interno ao autenticar."); }
        }

        [HttpPost("v2")]
        public async Task<IActionResult> AutenticarErpV2([FromServices] IAuth auth, [FromBody] AuthErpRequest request)
        {
            try
            {
                if (request == null ||
                    string.IsNullOrWhiteSpace(request.NomeBanco) ||
                    ((!request.BancoLocal || request.AcessoSuporte) && (string.IsNullOrWhiteSpace(request.LoginOperador) ||
                                              string.IsNullOrWhiteSpace(request.SenhaOperador))))
                    return Unauthorized("Dados de autenticação inválidos.");

                var ipCliente = ObterIpCliente();
                var response = await auth.AutenticarErpV2(request, ipCliente?.ToString());
                if (!response.BancoLocal)
                    await auth.LiberarIpTemporarioAsync(ipCliente, request.NomeBanco, request.LoginOperador);

                return Ok(response);
            }
            catch (UnauthorizedAccessException ex) { Console.Error.WriteLine($"[ERRO AUTH] {ex}"); return Unauthorized(ex.Message); }
            catch (Exception ex) { Console.Error.WriteLine($"[ERRO AUTH] {ex}"); return StatusCode(500, "Erro interno ao autenticar."); }
        }
        [HttpPost("Printer")]
        public async Task<IActionResult> AutenticarPrinter([FromServices] IAuth auth, [FromBody] AuthPrinterRequest request)
        {
            try
            {
                if (request == null ||
                    string.IsNullOrWhiteSpace(request.NomeBanco) ||
                    string.IsNullOrWhiteSpace(request.Cnpj))
                {
                    return Unauthorized("Dados de autenticação inválidos.");
                }

                var response = await auth.AutenticarPrinter(request);

                // Libera o IP real do restaurante no ipset por 12 horas
                await auth.LiberarIpTemporarioAsync(ObterIpCliente(), request.NomeBanco, "PRINTER RESTAURANTE");

                return Ok(response);
            }
            catch (UnauthorizedAccessException ex)
            {
                return Unauthorized(ex.Message);
            }
            catch
            {
                return StatusCode(500, "Erro interno ao autenticar printer.");
            }
        }

        private IPAddress? ObterIpCliente()
        {
            if (Request.Headers.TryGetValue("CF-Connecting-IP", out var cfIp) &&
                IPAddress.TryParse(cfIp.FirstOrDefault(), out var parsedCf))
            {
                return parsedCf;
            }

            if (Request.Headers.TryGetValue("X-Forwarded-For", out var fwdIp))
            {
                string? primeiroIp = fwdIp.FirstOrDefault()?.Split(',')[0].Trim();
                if (IPAddress.TryParse(primeiroIp, out var parsedFwd) && !IPAddress.IsLoopback(parsedFwd))
                    return parsedFwd;
            }

            if (Request.Headers.TryGetValue("X-Real-IP", out var realIp) &&
                IPAddress.TryParse(realIp.FirstOrDefault(), out var parsedReal) && !IPAddress.IsLoopback(parsedReal))
            {
                return parsedReal;
            }

            return HttpContext.Connection.RemoteIpAddress;
        }
    }
}
