using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static class WindowsTestTrust
{
    internal static async Task WithRootAsync(X509Certificate2 root, X509Certificate2 server, Func<Task> check)
    {
        // Use the disposable runner's machine store to avoid the per-user confirmation dialog.
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);
        RequireRoot(root, present: false);
        try
        {
            store.Add(root);
            VerifyTransition(root, server, installed: true);
            await check();
        }
        finally
        {
            store.Remove(root);
            RemoveCachedIssuer(root);
            VerifyTransition(root, server, installed: false);
        }
    }

    private static void RequireRoot(X509Certificate2 root, bool present)
    {
        using var view = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        view.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        bool found = false;
        foreach (var item in view.Certificates)
        {
            using (item)
                found |= item.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span);
        }
        if (found != present)
            throw new InvalidOperationException($"Unexpected test CA visibility in LocalMachine/Root. Present: {found}.");
    }

    private static void VerifyTransition(X509Certificate2 root, X509Certificate2 server, bool installed)
    {
        RequireRoot(root, installed);
        // A fresh store handle can see the change while the default chain engine still has
        // the previous result. Observe that state, then always resynchronize before testing it.
        using var chain = new X509Chain();
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        bool before = chain.Build(server);
        Console.WriteLine($"LocalMachine/Root present: {installed}. Before refresh: {Describe(before)}.");
        Refresh();
        bool trusted = chain.Build(server);
        Console.WriteLine($"After Windows chain refresh: {Describe(trusted)}.");
        if (installed)
        {
            if (!trusted || chain.ChainElements.Count != 2 ||
                !chain.ChainElements[0].Certificate.RawDataMemory.Span.SequenceEqual(server.RawDataMemory.Span) ||
                !chain.ChainElements[1].Certificate.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span))
                throw new InvalidOperationException("Windows did not build the exact test server chain to the installed CA.");
        }
        else if (trusted || !chain.ChainStatus.Any(status =>
            status.Status is X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain))
        {
            throw new InvalidOperationException("Windows did not reject the test server for missing trust after root removal.");
        }

        string Describe(bool valid) => $"{chain.ChainElements.Count} elements, " +
            (valid ? "trusted" : string.Join(", ", chain.ChainStatus.Select(status => status.Status)));
    }

    internal static void RemoveCachedIssuer(X509Certificate2 issuer)
    {
        // Schannel's certificate context can populate either intermediate store.
        foreach (var location in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
        {
            using var store = new X509Store(StoreName.CertificateAuthority, location);
            store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);
            store.Remove(issuer);
        }
    }

    internal static void Refresh()
    {
        // SslStream validates the server with the default (current-user) chain engine.
        if (!CertResyncCertificateChainEngine(IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not refresh the Windows current-user chain engine.");
    }

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CertResyncCertificateChainEngine(IntPtr chainEngine);
}
