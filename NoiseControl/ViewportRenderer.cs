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

using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Veldrid.SPIRV;

namespace Pachyderm.Desktop.Noise;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ViewportVertex(Vector3 Position, Vector4 Color, Vector3 Normal);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ViewportLabelVertex(Vector3 Position, Vector2 Offset, Vector2 UV);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ViewportCamera(Matrix4x4 ViewProjection, Vector4 Eye, Vector4 Viewport);

internal sealed class ViewportRenderer : IDisposable
{
    private readonly GraphicsDevice device;
    private readonly Swapchain swapchain;
    private readonly CommandList commands;
    private readonly DeviceBuffer cameraBuffer;
    private readonly ResourceLayout cameraLayout;
    private readonly ResourceLayout labelLayout;
    private readonly ResourceSet cameraSet;
    private readonly Shader[] geometryShaders;
    private readonly Shader[] labelShaders;
    private readonly Pipeline surfacePipeline;
    private readonly Pipeline ductPipeline;
    private readonly Pipeline outlinePipeline;
    private readonly Pipeline labelPipeline;
    private DeviceBuffer ducts, surfaces, outlines, labels;
    private uint ductCount, surfaceCount, outlineCount, labelCount;
    private Texture labelTexture;
    private TextureView labelTextureView;
    private ResourceSet labelSet;
    private readonly List<IDisposable> retiredResources = new();
    private readonly Queue<(Fence Fence, IDisposable[] Resources)> pendingDisposals = new();

    internal ViewportRenderer(GraphicsDevice device, Swapchain swapchain)
    {
        this.device = device;
        this.swapchain = swapchain;
        var factory = device.ResourceFactory;
        commands = factory.CreateCommandList();
        cameraBuffer = factory.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<ViewportCamera>(), BufferUsage.UniformBuffer));
        cameraLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Camera", ResourceKind.UniformBuffer, ShaderStages.Vertex)));
        cameraSet = factory.CreateResourceSet(new ResourceSetDescription(cameraLayout, cameraBuffer));
        labelLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("LabelTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("LabelSampler", ResourceKind.Sampler, ShaderStages.Fragment)));

        geometryShaders = LoadShaders("Geometry");
        labelShaders = LoadShaders("Labels");
        var geometryLayout = new VertexLayoutDescription(
            new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3),
            new VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4),
            new VertexElementDescription("Normal", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3));
        var textLayout = new VertexLayoutDescription(
            new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3),
            new VertexElementDescription("Offset", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2),
            new VertexElementDescription("TextureCoordinate", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2));

        surfacePipeline = CreatePipeline(PrimitiveTopology.TriangleList, geometryLayout, geometryShaders, true, cameraLayout);
        ductPipeline = CreatePipeline(PrimitiveTopology.LineList, geometryLayout, geometryShaders, true, cameraLayout);
        outlinePipeline = CreatePipeline(PrimitiveTopology.LineList, geometryLayout, geometryShaders, false, cameraLayout);
        labelPipeline = CreatePipeline(PrimitiveTopology.TriangleList, textLayout, labelShaders, false, cameraLayout, labelLayout);
    }

    private Shader[] LoadShaders(string name)
    {
        byte[] Read(string extension)
        {
            using var stream = typeof(ViewportRenderer).Assembly.GetManifestResourceStream($"ViewportShaders.{name}.{extension}");
            using var reader = new StreamReader(stream ?? throw new InvalidOperationException("Missing viewport shader."));
            return Encoding.UTF8.GetBytes(reader.ReadToEnd());
        }

        return device.ResourceFactory.CreateFromSpirv(
            new ShaderDescription(ShaderStages.Vertex, Read("vert"), "main"),
            new ShaderDescription(ShaderStages.Fragment, Read("frag"), "main"));
    }

    private Pipeline CreatePipeline(PrimitiveTopology topology, VertexLayoutDescription layout, Shader[] shaders,
        bool depth, params ResourceLayout[] resources) =>
        device.ResourceFactory.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleAlphaBlend,
            DepthStencilState = new DepthStencilStateDescription(depth, depth, ComparisonKind.LessEqual),
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid,
                FrontFace.CounterClockwise, true, false),
            PrimitiveTopology = topology,
            ResourceLayouts = resources,
            ShaderSet = new ShaderSetDescription(new[] { layout }, shaders),
            Outputs = swapchain.Framebuffer.OutputDescription
        });

    internal void SetDucts(ViewportVertex[] vertices)
    {
        ductCount = Upload(ref ducts, vertices);
    }

    internal void SetRooms(ViewportVertex[] faces, ViewportVertex[] lines)
    {
        surfaceCount = Upload(ref surfaces, faces);
        outlineCount = Upload(ref outlines, lines);
    }

    private uint Upload<T>(ref DeviceBuffer buffer, T[] vertices) where T : unmanaged
    {
        uint bytes = checked((uint)(vertices.Length * Marshal.SizeOf<T>()));
        // Scene edits must not wait for the whole GPU on the UI thread. Give the new
        // scene its own buffers and retain the previous ones until a submission fence
        // confirms that the GPU has finished using them.
        Retire(buffer);
        buffer = null;
        if (bytes == 0) return 0;
        buffer = device.ResourceFactory.CreateBuffer(new BufferDescription(bytes, BufferUsage.VertexBuffer));
        device.UpdateBuffer(buffer, 0, vertices);
        return (uint)vertices.Length;
    }

    private void Retire(IDisposable resource)
    {
        if (resource != null) retiredResources.Add(resource);
    }

    private void CollectCompletedResources()
    {
        while (pendingDisposals.TryPeek(out var batch) && batch.Fence.Signaled)
        {
            pendingDisposals.Dequeue();
            foreach (var resource in batch.Resources) resource.Dispose();
            batch.Fence.Dispose();
        }
    }

    internal void SetLabels(ViewportLabelVertex[] vertices, byte[] pixels, uint width, uint height)
    {
        Retire(labelSet);
        Retire(labelTextureView);
        Retire(labelTexture);
        labelSet = null;
        labelTextureView = null;
        labelTexture = null;
        labelCount = Upload(ref labels, vertices);
        labelTexture = device.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            width, height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        device.UpdateTexture(labelTexture, pixels, 0, 0, 0, width, height, 1, 0, 0);
        labelTextureView = device.ResourceFactory.CreateTextureView(labelTexture);
        labelSet = device.ResourceFactory.CreateResourceSet(new ResourceSetDescription(labelLayout,
            labelTextureView, device.LinearSampler));
    }

    internal void Draw(ViewportCamera camera)
    {
        CollectCompletedResources();
        commands.Begin();
        commands.SetFramebuffer(swapchain.Framebuffer);
        commands.ClearColorTarget(0, RgbaFloat.White);
        commands.ClearDepthStencil(1);
        commands.SetFullViewports();
        commands.UpdateBuffer(cameraBuffer, 0, camera);
        commands.SetPipeline(surfacePipeline);
        commands.SetGraphicsResourceSet(0, cameraSet);
        Draw(surfacePipeline, surfaces, surfaceCount);
        Draw(ductPipeline, ducts, ductCount);
        Draw(outlinePipeline, outlines, outlineCount);
        if (labelCount > 0)
        {
            commands.SetPipeline(labelPipeline);
            commands.SetGraphicsResourceSet(1, labelSet);
            commands.SetVertexBuffer(0, labels);
            commands.Draw(labelCount);
        }
        commands.End();
        if (retiredResources.Count == 0)
        {
            device.SubmitCommands(commands);
        }
        else
        {
            var fence = device.ResourceFactory.CreateFence(false);
            try { device.SubmitCommands(commands, fence); }
            catch
            {
                fence.Dispose();
                throw;
            }
            pendingDisposals.Enqueue((fence, retiredResources.ToArray()));
            retiredResources.Clear();
        }
        device.SwapBuffers(swapchain);
    }

    private void Draw(Pipeline pipeline, DeviceBuffer buffer, uint count)
    {
        if (count == 0) return;
        commands.SetPipeline(pipeline);
        commands.SetVertexBuffer(0, buffer);
        commands.Draw(count);
    }

    public void Dispose()
    {
        device.WaitForIdle();
        commands.Dispose();
        foreach (var batch in pendingDisposals)
        {
            foreach (var resource in batch.Resources) resource.Dispose();
            batch.Fence.Dispose();
        }
        pendingDisposals.Clear();
        foreach (var resource in retiredResources) resource.Dispose();
        retiredResources.Clear();
        ducts?.Dispose();
        surfaces?.Dispose();
        outlines?.Dispose();
        labels?.Dispose();
        labelSet?.Dispose();
        labelTextureView?.Dispose();
        labelTexture?.Dispose();
        surfacePipeline.Dispose();
        ductPipeline.Dispose();
        outlinePipeline.Dispose();
        labelPipeline.Dispose();
        foreach (var shader in geometryShaders.Concat(labelShaders)) shader.Dispose();
        cameraSet.Dispose();
        cameraBuffer.Dispose();
        cameraLayout.Dispose();
        labelLayout.Dispose();
    }
}
