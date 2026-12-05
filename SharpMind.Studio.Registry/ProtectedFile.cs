using System.Security.Cryptography;

namespace SharpMind.Studio.Registry;

/// <summary>
/// Local file storage for small secrets (session tokens, the instance key).
/// </summary>
/// <remarks>
/// Windows: DPAPI, scoped to the current user, so another account on the machine cannot read it.
/// Elsewhere: the bytes at rest with <c>0600</c> on the file and <c>0700</c> on its directory.
/// That is not encryption, but these are machine-local identities — anyone who can read the
/// file can already run code as that user — and it keeps the behaviour consistent instead of
/// silently losing the key on every launch.
/// </remarks>
internal static class ProtectedFile
{
    /// <summary>Read and unprotect a file. Callers handle IO and crypto failures.</summary>
    public static byte[] Read(string path) =>
        OperatingSystem.IsWindows()
            ? ProtectedData.Unprotect(File.ReadAllBytes(path), optionalEntropy: null, DataProtectionScope.CurrentUser)
            : File.ReadAllBytes(path);

    /// <summary>Protect and write a file, creating its directory if needed.</summary>
    public static void Write(string path, byte[] plain)
    {
        string? directory = Path.GetDirectoryName(path);

        if (directory is not null)
        {
            Directory.CreateDirectory(directory);

            if (!OperatingSystem.IsWindows())
                SetMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        if (OperatingSystem.IsWindows())
        {
            File.WriteAllBytes(path, ProtectedData.Protect(plain, optionalEntropy: null, DataProtectionScope.CurrentUser));
            return;
        }

        File.WriteAllBytes(path, plain);
        SetMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static void SetMode(string path, UnixFileMode mode)
    {
        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (Exception)
        {
            // Best effort: some filesystems (e.g. mounted shares) reject chmod.
        }
    }
}
