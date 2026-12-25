using System.ComponentModel;
using System.Runtime.InteropServices;
using BingDaily.Core;
using BingDaily.Core.Translation;

namespace BingDaily.App;

/// <summary>
/// Keeps the translator key in the Windows Credential Manager, encrypted for this Windows user; it is never written to
/// the settings, the database or its backups.
/// </summary>
internal sealed class WindowsAccountStore : ITranslatorAccountStore
{
    private const int Generic = 1, LocalMachine = 2, NotFound = 1168;

    /// <summary>A trial run must not touch the real key.</summary>
    private static string Target { get; } = "Bing Daily: Azure Translator"
        + (Environment.GetEnvironmentVariable("BING_DAILY_DATA") is { Length: > 0 } ? $" ({AppSettings.DataFolder})" : "");

    public TranslatorAccount? Load()
    {
        if (!CredRead(Target, Generic, 0, out var pointer))
            return Marshal.GetLastPInvokeError() is NotFound ? null : throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return new TranslatorAccount(Marshal.PtrToStringUni(credential.Blob, credential.BlobSize / 2), credential.UserName ?? "");
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public void Save(TranslatorAccount account)
    {
        var blob = Marshal.StringToCoTaskMemUni(account.Key);
        try
        {
            var credential = new Credential
            {
                Type = Generic, Persist = LocalMachine, TargetName = Target, UserName = account.Region,
                Blob = blob, BlobSize = account.Key.Length * 2,
            };
            if (!CredWrite(ref credential, 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
        }
    }

    public void Delete()
    {
        if (!CredDelete(Target, Generic, 0) && Marshal.GetLastPInvokeError() is not NotFound)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int BlobSize;
        public nint Blob;
        public int Persist;
        public int AttributeCount;
        public nint Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out nint credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint buffer);
}
