using HelpDeskAPI.DAO.Interface;
using HelpDeskAPI.Models;
using Microsoft.AspNetCore.Mvc;
using System;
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
                var response = await auth.AutenticarErp(request);
                return Ok(response);
            }
            catch (Exception ex)
            {
                return BadRequest(ex.Message);
            }
        }
    }
}
