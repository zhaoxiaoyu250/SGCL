using System.Runtime.InteropServices;

namespace ShiningGlowCraftLauncher.Services;

/// <summary>通过 Win32 API 精确检测系统物理内存。</summary>
public static class MemoryDetector
{
    /// <summary>建议最大可分配内存占总物理内存的比例。</summary>
    private const double MaxRamRatio = 0.8;
    /// <summary>检测失败时的兜底建议值（MB）。</summary>
    private const int FallbackMaxAllowedMb = 8192;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;

        public MEMORYSTATUSEX()
        {
            dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    /// <summary>返回 (总物理内存 MB, 建议最大可分配 MB = 80%)。</summary>
    public static (int TotalMb, int MaxAllowedMb) Detect()
    {
        try
        {
            var mem = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(mem))
            {
                int total = (int)(mem.ullTotalPhys / (1024 * 1024));
                return (total, (int)(total * MaxRamRatio));
            }
        }
        catch
        {
            // 忽略，返回默认
        }
        return (0, FallbackMaxAllowedMb);
    }
}
