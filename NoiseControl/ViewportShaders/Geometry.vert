#version 450
layout(set = 0, binding = 0) uniform Camera
{
    mat4 ViewProjection;
    vec4 Eye;
    vec4 Viewport;
};
layout(location = 0) in vec3 Position;
layout(location = 1) in vec4 Color;
layout(location = 2) in vec3 Normal;
layout(location = 0) out vec4 VertexColor;
layout(location = 1) out vec3 VertexNormal;
layout(location = 2) out vec3 ToEye;
void main()
{
    gl_Position = ViewProjection * vec4(Position, 1.0);
    VertexColor = Color;
    VertexNormal = Normal;
    ToEye = Eye.xyz - Position;
}
