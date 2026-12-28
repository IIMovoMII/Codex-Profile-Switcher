using System.Runtime.InteropServices;
using System.Text;

namespace Switcher.Infrastructure.Processes;

internal static class CodexDesktopPackage
{
    private const string PackageFamily = "OpenAI.Codex_2p2nqsd0c76g0";
    private const int InsufficientBuffer = 122;

    // Use the current user's package registrations so discovery works after Desktop has exited.
    public static IReadOnlyList<string> FindInstallRoots()
    {
        if (!OperatingSystem.IsWindows()) return [];
        uint count = 0, length = 0;
        if (GetPackagesByPackageFamily(PackageFamily, ref count, null, ref length, IntPtr.Zero) != InsufficientBuffer) return [];

        var names = new IntPtr[count];
        var buffer = Marshal.AllocHGlobal(checked((int)length * sizeof(char)));
        try
        {
            if (GetPackagesByPackageFamily(PackageFamily, ref count, names, ref length, buffer) != 0) return [];
            var roots = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var name = Marshal.PtrToStringUni(names[i]);
                uint pathLength = 0;
                if (name is null || GetPackagePathByFullName(name, ref pathLength, null) != InsufficientBuffer) continue;
                var path = new StringBuilder(checked((int)pathLength));
                if (GetPackagePathByFullName(name, ref pathLength, path) == 0) roots.Add(path.ToString());
            }
            return roots;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string packageFamilyName, ref uint count,
        [Out] IntPtr[]? packageFullNames, ref uint bufferLength, IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string packageFullName, ref uint pathLength, StringBuilder? path);
}
