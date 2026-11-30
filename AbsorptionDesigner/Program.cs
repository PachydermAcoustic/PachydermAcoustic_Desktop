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
