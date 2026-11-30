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

#version 450
layout(set = 0, binding = 0) uniform Camera
{
    mat4 ViewProjection;
    vec4 Eye;
    vec4 Viewport;
};
layout(location = 0) in vec3 Position;
layout(location = 1) in vec2 Offset;
layout(location = 2) in vec2 TextureCoordinate;
layout(location = 0) out vec2 UV;
void main()
{
    gl_Position = Eye.w == 0.0
        ? vec4(-1.0, Viewport.z, 0.0, 1.0)
        : ViewProjection * vec4(Position, 1.0);
    gl_Position.xy += gl_Position.w * vec2(2.0 * Offset.x / Viewport.x,
        -2.0 * Offset.y * Viewport.z / Viewport.y);
    UV = TextureCoordinate;
}
