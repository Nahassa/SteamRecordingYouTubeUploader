using System.Runtime.InteropServices;
using SteamRecordingCompanion.Core.Execution;

namespace SteamRecordingCompanion.Gui;

/// <summary>
/// Windows' Recycle Bin, through the shell's own file operation so a recycled clip can be put
/// back from the bin like anything else deleted in Explorer.
///
/// A folder too big for the bin would be deleted outright by the shell. Asking it to warn first
/// (FOF_WANTNUKEWARNING) turns that into Windows' own "delete permanently?" question rather than a
/// silent loss; answering no leaves the folder where it was. Elsewhere there is no bin, and the
/// app does not delete outright, so the feature is off.
/// </summary>
public sealed class RecycleBin : IRecycleBin
{
    public bool IsAvailable => OperatingSystem.IsWindows();

    public bool Recycle(string folder)
    {
        if (!OperatingSystem.IsWindows()) return false;

        var operation = new ShFileOpStruct
        {
            wFunc = FO_DELETE,
            // Double-null terminated, as the shell requires of its path lists.
            pFrom = Path.GetFullPath(folder) + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
        };

        int result = SHFileOperationW(ref operation);
        return result == 0 && !operation.fAnyOperationsAborted && !Directory.Exists(folder);
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref ShFileOpStruct lpFileOp);
}
