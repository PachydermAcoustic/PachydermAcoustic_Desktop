#version 450
layout(set = 1, binding = 0) uniform texture2D LabelTexture;
layout(set = 1, binding = 1) uniform sampler LabelSampler;
layout(location = 0) in vec2 UV;
layout(location = 0) out vec4 OutputColor;
void main()
{
    OutputColor = texture(sampler2D(LabelTexture, LabelSampler), UV);
}
