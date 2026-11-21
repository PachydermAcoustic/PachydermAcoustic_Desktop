#if WINDOWS
using System.Runtime.InteropServices;
using Eto.Veldrid;
using Eto.Veldrid.Wpf;
using Veldrid;

namespace Pachyderm.Desktop.Noise;

// A tab can load its native child before layout gives it a size. The package
// passes that zero size to the depth texture. Start at 1x1 and let Resize adopt
// the actual viewport dimensions once the tab has been laid out.
internal sealed class ViewportWpfHandler : WpfVeldridSurfaceHandler, VeldridSurface.IHandler
{
    Swapchain VeldridSurface.IHandler.CreateSwapchain()
    {
        var size = RenderSize;
        var source = SwapchainSource.CreateWin32(WinFormsControl.Handle,
            Marshal.GetHINSTANCE(typeof(VeldridSurface).Module));
        var options = Widget.GraphicsDeviceOptions;
        return Widget.GraphicsDevice.ResourceFactory.CreateSwapchain(new SwapchainDescription(
            source, (uint)Math.Max(1, size.Width), (uint)Math.Max(1, size.Height),
            options.SwapchainDepthFormat, options.SyncToVerticalBlank, options.SwapchainSrgbFormat));
    }
}
#endif
