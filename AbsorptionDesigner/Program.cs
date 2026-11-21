using System.IO;
using System.Linq;
using System.Text.Json;
using Eto.Forms;
using Pachyderm_Acoustic.UI;

internal static class Program
{
    private sealed record Buildup(string Code, bool Finite, bool Transmission, double WidthM, double HeightM);

    [STAThread]
    private static void Main(string[] args)
    {
        var application = Pachyderm.Desktop.DesktopApplication.Create();
        application.Initialized += (_, _) =>
        {
            try
            {
                using var designer = new Pach_Absorption_Designer();
                if (args.Length != 0)
                {
                    var data = JsonSerializer.Deserialize<Buildup>(File.ReadAllText(args[0]))
                        ?? throw new InvalidDataException("The buildup file is empty.");
                    designer.Load_Buildup(data.Code, data.Finite, data.Transmission, data.WidthM, data.HeightM);
                }

                designer.ShowModal();
                if (designer.Result == Pach_Absorption_Designer.AbsorptionModelResult.Cancel) return;
                using var save = new SaveFileDialog { Title = "Save material buildup" };
                save.Filters.Add(new FileFilter("Pachyderm buildup", ".json"));
                if (save.ShowDialog(null) != DialogResult.Ok) return;

                var buildup = new Buildup(string.Concat(designer.Material_Layers().Select(layer => layer.LayerCode())),
                    designer.Is_Finite, designer.Assign_Transmission, designer.Sample_X, designer.Sample_Y);
                File.WriteAllText(save.FileName, JsonSerializer.Serialize(buildup, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Absorption Designer", MessageBoxType.Error);
            }
            finally
            {
                application.Quit();
            }
        };
        application.Run();
    }
}
