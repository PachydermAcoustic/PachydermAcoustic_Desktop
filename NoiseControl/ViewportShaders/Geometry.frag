#version 450
layout(location = 0) in vec4 VertexColor;
layout(location = 1) in vec3 VertexNormal;
layout(location = 2) in vec3 ToEye;
layout(location = 0) out vec4 OutputColor;
void main()
{
    // Room normals point inward. Keep the far walls so the interior is visible.
    if (dot(VertexNormal, ToEye) < 0.0)
        discard;
    OutputColor = VertexColor;
}
