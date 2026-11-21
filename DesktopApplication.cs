using System.Reflection;
using System.Runtime.InteropServices;
using Eto.Forms;
using Pachyderm_Acoustic.Environment;

namespace Pachyderm.Desktop;

internal static class DesktopApplication
{
    internal static Application Create()
    {
        if (OperatingSystem.IsWindows())
            return new Application(Eto.Platforms.Wpf);

        NativeLibrary.SetDllImportResolver(typeof(Smart_Material).Assembly, ResolveUnixFftw);
        return new Application(OperatingSystem.IsMacOS() ? Eto.Platforms.Mac64 : Eto.Platforms.Gtk);
    }

    private static IntPtr ResolveUnixFftw(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        string library = name switch
        {
            "libfftw3-3.dll" => "libfftw3",
            "libfftw3f-3.dll" => "libfftw3f",
            _ => null
        };
        if (library == null) return IntPtr.Zero;

        string[] candidates = OperatingSystem.IsMacOS()
            ? new[] { library + ".3.dylib", library + ".dylib", "/opt/homebrew/lib/" + library + ".3.dylib", "/usr/local/lib/" + library + ".3.dylib" }
            : new[] { library + ".so.3", library + ".so" };
        foreach (string candidate in candidates)
            if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out IntPtr handle))
                return handle;

        return IntPtr.Zero;
    }
}
