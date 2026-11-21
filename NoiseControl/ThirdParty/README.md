# GPU viewport dependencies

The Noise Control viewport uses Eto.Veldrid 0.2.0, Veldrid 4.9.0 and Veldrid.SPIRV 1.0.15. Eto.Veldrid and the managed Veldrid libraries use MIT licenses. Their notices are included here, together with notices for Vk, NativeLibraryLoader, Vortice, and SharpGen. Veldrid.SPIRV includes native shader compiler components from SPIRV-Cross, shaderc, glslang, SPIRV-Tools and SPIRV-Headers. Their upstream license texts are included as well.

The platform handlers are Eto.Veldrid.Wpf on Windows, Eto.Veldrid.Mac64 on macOS, and Eto.Veldrid.Gtk on Linux. All are part of the Eto.Veldrid project.

## Inherited WPF license issue

Eto.Platform.Wpf 2.8.3 already depends on Extended.Wpf.Toolkit 3.6.0. Eto.Veldrid.Wpf 0.2.0 also pins that version. Extended.Wpf.Toolkit 3.6.0 declares the Microsoft Public License (MS-PL). The Free Software Foundation lists MS-PL as incompatible with the GNU GPL. This inherited dependency requires resolution before declaring the full Windows distribution GPLv3-compatible. These notices document the dependency and preserve its license. They do not resolve that incompatibility.

Sources:
- https://github.com/picoe/Eto.Veldrid
- https://github.com/veldrid/veldrid
- https://github.com/veldrid/veldrid-spirv
- https://www.nuget.org/packages/Eto.Platform.Wpf/2.8.3
- https://www.nuget.org/packages/Eto.Veldrid.Wpf/0.2.0
- https://www.nuget.org/packages/Extended.Wpf.Toolkit/3.6.0
- https://www.gnu.org/licenses/license-list.html#ms-pl
