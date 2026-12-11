using HelpDeskAPI.Models;
using System.Net;
using System.Threading.Tasks;

namespace HelpDeskAPI.DAO.Interface
{
    public interface IAuth
    {
        Task<AuthErpResponse> AutenticarErp(AuthErpRequest request, string? ipCliente = null);
        Task LiberarIpTemporarioAsync(IPAddress? remoteIp, string? nomeBanco = null, string? loginOperador = null);
        Task<AuthErpResponse> AutenticarPrinter(AuthPrinterRequest request);

    }
}
