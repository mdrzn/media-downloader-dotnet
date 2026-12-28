using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace MediaDownloader;

// Generic credentials are isolated by full URL, including port and path.
// Changing a custom endpoint never forwards the previous endpoint's key.
static class ChapterKeys
{
    const int Generic = 1, LocalMachine = 2, NotFound = 1168;
    static string Name(Uri address) => "MediaDownloader/chapters/" + address.AbsoluteUri;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public int Flags, Type;
        public string TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public int Size;
        public IntPtr Blob;
        public int Persist, Count;
        public IntPtr Attributes, Alias;
        public string UserName;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredReadW(string name, int type, int flags, out IntPtr data);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref Credential data, int flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string name, int type, int flags);
    [DllImport("advapi32.dll")] static extern void CredFree(IntPtr data);

    public static string? Read(Uri url)
    {
        if (!CredReadW(Name(url), Generic, 0, out var data))
        {
            if (Marshal.GetLastWin32Error() == NotFound) return null;
            throw new Win32Exception();
        }
        try
        {
            var c = Marshal.PtrToStructure<Credential>(data);
            return Marshal.PtrToStringUni(c.Blob, c.Size / 2);
        }
        finally { CredFree(data); }
    }

    public static void Set(Uri url, string value)
    {
        if (value.Length == 0)
        {
            if (!CredDeleteW(Name(url), Generic, 0) && Marshal.GetLastWin32Error() != NotFound)
                throw new Win32Exception();
            return;
        }
        if (value.Length > 1280 || value.Any(c => c < 33 || c > 126)) throw new ArgumentException(L("Invalid API key."));
        var c = new Credential {
            TargetName = Name(url), UserName = "MediaDownloader", Type = Generic,
            Persist = LocalMachine, Size = Encoding.Unicode.GetByteCount(value), Blob = Marshal.StringToCoTaskMemUni(value)
        };
        try { if (!CredWriteW(ref c, 0)) throw new Win32Exception(); }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(c.Blob); }
    }
}
