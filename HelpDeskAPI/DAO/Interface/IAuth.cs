using HelpDeskAPI.Models;
using System.Threading.Tasks;

namespace HelpDeskAPI.DAO.Interface
{
    public interface IAuth
    {
        Task<AuthErpResponse> AutenticarErp(AuthErpRequest request);
    }
}
