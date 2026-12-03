# GPU viewport dependencies

The Noise Control viewport uses Eto.Veldrid 0.2.0, Veldrid 4.9.0 and Veldrid.SPIRV 1.0.15. Eto.Veldrid and the managed Veldrid libraries use MIT licenses. Their notices are included here, together with notices for Vk, NativeLibraryLoader, Vortice, and SharpGen. Veldrid.SPIRV includes native shader compiler components from SPIRV-Cross, shaderc, glslang, SPIRV-Tools and SPIRV-Headers. Their upstream license texts are included as well.

The platform handlers are Eto.Veldrid.Wpf on Windows, Eto.Veldrid.Mac64 on macOS, and Eto.Veldrid.Gtk on Linux. All are part of the Eto.Veldrid project.

## Windows viewport adapter

Noise Control uses the original MIT-licensed Eto.Veldrid.Wpf 0.2.0 DLL with Eto's WPF 2.12 backend. The adapter DLL has no Xceed assembly reference. The build uses it directly to avoid the older Xceed dependency declared by its NuGet package.

Sources:
- https://github.com/picoe/Eto.Veldrid
- https://github.com/veldrid/veldrid
- https://github.com/veldrid/veldrid-spirv
- https://github.com/picoe/Eto/releases/tag/2.12.0
- https://www.nuget.org/packages/Eto.Veldrid.Wpf/0.2.0
