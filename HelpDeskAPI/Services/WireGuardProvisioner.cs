using System;
using System.Diagnostics;

namespace HelpDeskAPI.Services // <-- Ajuste para o mesmo namespace da classe Auth
{
    public static class WireGuardProvisioner
    {
        private const string ServerPublicKey = "C4lSLQkArCBGlrp7kAqZYfV0YbWE9F+hA0Ns4wUvlXA=";
        private const string EndpointPublico = "201.20.185.195:51820";
        private const string GatewayHost = "10.83.119.1";

        public static (string PublicKey, string ConfiguracaoConf) GerarERegistrarTerminal(string ipVpn)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/usr/bin/ssh",
                Arguments = $"-i /var/www/.ssh/id_wg_provisioner -o StrictHostKeyChecking=no wg-provisioner@{GatewayHost} \"sudo /usr/local/bin/registrar-peer-vpn.sh '{ipVpn}'\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi)!;
            string saida = proc.StandardOutput.ReadToEnd().Trim();
            string erro = proc.StandardError.ReadToEnd().Trim();
            proc.WaitForExit(10000);

            if (proc.ExitCode != 0 || !saida.Contains('|'))
                throw new InvalidOperationException($"Falha ao provisionar VPN ({proc.ExitCode}): {erro}");

            var partes = saida.Split('|');
            string publicKey = partes[0];
            string privateKey = partes[1];

            string conf = $@"[Interface]
                            PrivateKey = {privateKey}
                            Address = {ipVpn}/32

                            [Peer]
                            PublicKey = {ServerPublicKey}
                            Endpoint = {EndpointPublico}
                            AllowedIPs = 10.83.119.30/32
                            PersistentKeepalive = 25";

            return (publicKey, conf);
        }
    }
}

