namespace HelpDeskAPI.Models
{
    public class AuthErpRequest
    {
        public string NomeBanco { get; set; } = string.Empty;
        public string LoginOperador { get; set; } = string.Empty;
        public string SenhaOperador { get; set; } = string.Empty;
        public string HashTerminal { get; set; } = string.Empty;
        public string SerialLegado { get; set; } = string.Empty;
        public string NomeTerminal { get; set; } = string.Empty;
        public bool BancoLocal { get; set; }
        public string CodigoLicenca { get; set; } = string.Empty;
        public bool AcessoSuporte { get; set; }
        public bool ModoDebug { get; set; } = false;
    }

    public class AuthPrinterRequest
    {
        public string NomeBanco { get; set; } = string.Empty;
        public string Cnpj { get; set; } = string.Empty;
    }


    public class AuthErpResponse
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool BancoLocal { get; set; }
        public string LoginSQL { get; set; } = string.Empty;
        public string SenhaSQL { get; set; } = string.Empty;
        public string ChaveDados { get; set; } = string.Empty;
        public bool EhSuporte { get; set; } = false;
        public bool UsaVPN { get; set; } = false;
        public string ServidorSQL { get; set; } = "api.lbsystemsoftware.com.br,33208";
        public string ConfiguracaoVpn { get; set; } = string.Empty;
    }
}
