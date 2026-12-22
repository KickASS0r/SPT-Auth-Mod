using System.Security.Cryptography.X509Certificates;

namespace SptAuth.Host;

/// <summary>
/// Trust for the server's own certificate (user\certs\server.crt), so the browser opens the SIC without a warning.
/// SPT makes this certificate itself (self-signed, CN=localhost, names 127.0.0.1 and localhost), one per installation.
/// It goes into "Trusted Root Certification Authorities" of the current Windows user only; Windows asks once.
/// Only the public certificate is read, never server.key.
/// </summary>
public partial class MainWindow
{
    private string CertPath => Path.Combine(RuntimeFolder, "user", "certs", "server.crt");

    private void WireCert()
    {
        CertButton.Click += async (_, _) => await ToggleCert();
    }

    private X509Certificate2? LoadCert(out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(CertPath))
            {
                error = Text.T("certMissing");
                return null;
            }
            return X509CertificateLoader.LoadCertificateFromFile(CertPath);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static bool IsTrusted(X509Certificate2 cert)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, validOnly: false);
        bool trusted = found.Count > 0;
        foreach (var c in found) c.Dispose();
        return trusted;
    }

    private void ShowCertState()
    {
        using var cert = LoadCert(out var error);
        if (cert is null)
        {
            CertStateText.Text = error;
            CertButton.IsEnabled = false;
            CertButton.Content = Text.T("certTrust");
            return;
        }
        bool trusted;
        try { trusted = IsTrusted(cert); }
        catch (Exception ex)
        {
            CertStateText.Text = ex.Message;
            CertButton.IsEnabled = false;
            return;
        }
        CertButton.IsEnabled = true;
        CertButton.Content = Text.T(trusted ? "certRemove" : "certTrust");
        CertStateText.Text = Text.F(trusted ? "certTrusted" : "certNotTrusted", cert.Thumbprint[..12]);
    }

    private async Task ToggleCert()
    {
        using var cert = LoadCert(out var error);
        if (cert is null)
        {
            CertStateText.Text = error;
            return;
        }
        bool trusted = IsTrusted(cert);
        if (!trusted && !await Confirm(Text.T("certTrustTitle"), Text.T("certTrustText"), Text.T("certTrust")))
            return;
        if (trusted && !await Confirm(Text.T("certRemoveTitle"), Text.T("certRemoveText"), Text.T("certRemove")))
            return;
        CertButton.IsEnabled = false;
        // Windows shows its own security question for the root store; it blocks, so not on the UI thread
        string? failed = await Task.Run(() =>
        {
            try
            {
                using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
                store.Open(OpenFlags.ReadWrite);
                using var publicOnly = X509CertificateLoader.LoadCertificate(cert.RawData);
                if (trusted) store.Remove(publicOnly);
                else store.Add(publicOnly);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        });
        ShowCertState();
        bool now = IsTrusted(cert);
        if (failed != null || now == trusted)
            HostLine(Text.F("certFailed", failed ?? Text.T("certCancelled")), LineKind.Warning);
        else
            HostLine(Text.T(now ? "certDoneTrust" : "certDoneRemove"), LineKind.Host);
    }
}
