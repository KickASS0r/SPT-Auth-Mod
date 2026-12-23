using System.Security.Cryptography.X509Certificates;

namespace SptAuth.Host;

/// <summary>
/// Up to 1.10.1 this program could put the server's own certificate (user\certs\server.crt) into "Trusted Root
/// Certification Authorities" of the Windows user. That made Windows trust everything signed with user\certs\server.key,
/// so it is gone; what is left takes such a trust back.
/// Only the public certificate is read, never server.key.
/// </summary>
public partial class MainWindow
{
    private string CertPath => Path.Combine(RuntimeFolder, "user", "certs", "server.crt");

    private void WireCert()
    {
        CertButton.Click += async (_, _) => await RemoveCertTrust();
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
            CertButton.IsVisible = false;
            return;
        }
        bool trusted;
        try { trusted = IsTrusted(cert); }
        catch (Exception ex)
        {
            CertStateText.Text = ex.Message;
            CertButton.IsVisible = false;
            return;
        }
        CertButton.IsEnabled = true;
        CertButton.IsVisible = trusted;
        CertButton.Content = Text.T("certRemove");
        CertStateText.Text = Text.F(trusted ? "certTrusted" : "certNotTrusted", cert.Thumbprint[..12]);
    }

    private async Task RemoveCertTrust()
    {
        using var cert = LoadCert(out var error);
        if (cert is null)
        {
            CertStateText.Text = error;
            return;
        }
        if (!IsTrusted(cert) || !await Confirm(Text.T("certRemoveTitle"), Text.T("certRemoveText"), Text.T("certRemove")))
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
                store.Remove(publicOnly);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        });
        ShowCertState();
        if (failed != null || IsTrusted(cert))
            HostLine(Text.F("certFailed", failed ?? Text.T("certCancelled")), LineKind.Warning);
        else
            HostLine(Text.T("certDoneRemove"), LineKind.Host);
    }
}
