//'Pachyderm-Acoustic: Geometrical Acoustics for Rhinoceros (GPL)
//'
//'This file is part of Pachyderm-Acoustic.
//'
//'Copyright (c) 2008-2026, Open Research in Acoustical Science and Education, Inc. - a 501(c)3 nonprofit
//'Pachyderm-Acoustic is free software; you can redistribute it and/or modify
//'it under the terms of the GNU General Public License as published
//'by the Free Software Foundation; either version 3 of the License, or
//'(at your option) any later version.
//'Pachyderm-Acoustic is distributed in the hope that it will be useful,
//'but WITHOUT ANY WARRANTY; without even the implied warranty of
//'MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
//'GNU General Public License for more details.
//'
//'You should have received a copy of the GNU General Public
//'License along with Pachyderm-Acoustic; if not, write to the Free Software
//'Foundation, Inc., 675 Mass Ave, Cambridge, MA 02139, USA.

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
