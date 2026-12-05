namespace HelpDeskAPI.Models
{
    public class AuthErpRequest
    {
        public string NomeBanco { get; set; } = string.Empty;
        public string LoginOperador { get; set; } = string.Empty;
        public string SenhaOperador { get; set; } = string.Empty;
    }

    public class AuthErpResponse
    {
        public string LoginSQL { get; set; } = string.Empty;
        public string SenhaSQL { get; set; } = string.Empty;
    }
}
