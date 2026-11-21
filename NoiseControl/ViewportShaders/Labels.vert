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
