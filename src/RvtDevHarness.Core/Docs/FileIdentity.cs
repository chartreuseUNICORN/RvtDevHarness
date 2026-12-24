using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RvtDevHarness.Core.Docs
{
    /// <summary>Whether two paths name the same file on disk.</summary>
    internal enum FileIdentityResult
    {
        /// <summary>Not determined: a file is missing or unreadable, or the query failed. Callers must fail safe.</summary>
        Unknown = 0,
        SameFile = 1,
        DifferentFile = 2,
    }

    /// <summary>
    /// File identity by volume serial number + file index (<c>GetFileInformationByHandle</c>), so aliases of one file
    /// (mapped drive vs UNC, subst, <c>\\localhost\C$</c>, <c>\\?\</c>, hard links) compare equal where a text
    /// comparison of the paths cannot. Revit-free; Windows only.
    /// </summary>
    internal static class FileIdentity
    {
        internal static FileIdentityResult Compare(string? a, string? b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return FileIdentityResult.Unknown;
            }

            if (!TryGetId(a!, out var left) || !TryGetId(b!, out var right))
            {
                return FileIdentityResult.Unknown;
            }

            return left.Volume == right.Volume && left.IndexHigh == right.IndexHigh && left.IndexLow == right.IndexLow
                ? FileIdentityResult.SameFile
                : FileIdentityResult.DifferentFile;
        }

        private struct Id
        {
            public uint Volume;
            public uint IndexHigh;
            public uint IndexLow;
        }

        private static bool TryGetId(string path, out Id id)
        {
            id = default;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    if (!GetFileInformationByHandle(stream.SafeFileHandle, out var info))
                    {
                        return false;
                    }

                    id = new Id { Volume = info.VolumeSerialNumber, IndexHigh = info.FileIndexHigh, IndexLow = info.FileIndexLow };
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                                       ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                return false;
            }
        }

        // BY_HANDLE_FILE_INFORMATION (fileapi.h); the three FILETIMEs are flattened to low/high DWORD pairs.
        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public uint CreationTimeLow;
            public uint CreationTimeHigh;
            public uint LastAccessTimeLow;
            public uint LastAccessTimeHigh;
            public uint LastWriteTimeLow;
            public uint LastWriteTimeHigh;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);
    }
}
