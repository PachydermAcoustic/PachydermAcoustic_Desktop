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

using System;
using System.Collections.Generic;
using Pachyderm_Acoustic.Pach_Graphics;

namespace Pachyderm.Desktop.Noise
{
    // Palette settings follow Color_Output_Control in Classes_UI Components.cs.
    // Evaluation stays in the existing Universal HSV_colorscale implementation.
    internal sealed class DuctColorPalette
    {
        internal static readonly DuctColorPalette Roygbiv = new DuctColorPalette("ROYGBIV", 0, 4.0 / 3.0, 1, 0, 1, 1);
        internal static readonly DuctColorPalette Roy = new DuctColorPalette("ROY", 0, 1.0 / 3.0, 1, 0, 1, 0);
        internal static readonly DuctColorPalette Ygb = new DuctColorPalette("YGB", Math.PI / 3.0, 2.0 / 3.0, 1, 0, 1, 0);
        internal static readonly DuctColorPalette WhiteBlack = new DuctColorPalette("W-B", 0, 0, 0, 0, 1, -1);
        internal static readonly DuctColorPalette RedBlack = new DuctColorPalette("R-B", 0, 0, 1, 0, 1, -1);
        internal static IReadOnlyList<DuctColorPalette> All { get; } =
            Array.AsReadOnly(new[] { Roygbiv, Roy, Ygb, WhiteBlack, RedBlack });

        private readonly double hueOffset, hueBreadth, saturationOffset, saturationBreadth, valueOffset, valueBreadth;
        internal string Name { get; }

        private DuctColorPalette(string name, double hueOffset, double hueBreadth,
            double saturationOffset, double saturationBreadth, double valueOffset, double valueBreadth)
        {
            Name = name;
            this.hueOffset = hueOffset;
            this.hueBreadth = hueBreadth;
            this.saturationOffset = saturationOffset;
            this.saturationBreadth = saturationBreadth;
            this.valueOffset = valueOffset;
            this.valueBreadth = valueBreadth;
        }

        /// <summary>Creates a scale and its preview bitmap. The caller owns the bitmap.</summary>
        internal HSV_colorscale Create(int height, int width, bool discretize = false, int steps = 12) =>
            new HSV_colorscale(height, width, hueOffset, hueBreadth, saturationOffset, saturationBreadth,
                valueOffset, valueBreadth, discretize, steps);
    }
}
