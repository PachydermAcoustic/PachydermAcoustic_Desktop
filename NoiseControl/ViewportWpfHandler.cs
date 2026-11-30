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
