using System.Globalization;
using System.Text.RegularExpressions;

public record Filter(string Type, double F, double G, double Q);

public class Profile
{
    public int[] Cal { get; set; } = { -3, 2, 0 };       // punto de partida: menos graves, más medios
    public int[] Custom { get; set; } = new int[5];
    public string Style { get; set; } = "Flat";
    public string AutoEq { get; set; } = "";
}

public static class Eq
{
    public static readonly Dictionary<string, Filter[]> Presets = new()
    {
        ["Flat"] = [],
        ["Rock"] = [new("LSC",100,3,0.7), new("PK",500,-2,1), new("PK",3000,2,1), new("HSC",9000,2,0.7)],
        ["Jazz"] = [new("LSC",120,2,0.7), new("PK",400,1,1), new("PK",2500,-1,1.2), new("HSC",8000,1.5,0.7)],
        ["Hip-Hop"] = [new("LSC",80,4.5,0.8), new("PK",300,-2,1), new("PK",2000,1,1), new("HSC",10000,1,0.7)],
        ["Bass Boost"] = [new("LSC",90,6,0.7), new("PK",250,-1.5,1)],
        ["Cine"] = [new("LSC",70,3,0.7), new("PK",2500,2.5,0.9), new("HSC",9000,1,0.7)],
        ["Gaming"] = [new("LSC",100,-2,0.7), new("PK",2500,3,1), new("PK",5000,2,2)],
        ["Personalizado"] = []
    };

    // Solo se aceptan filtros numéricos: un perfil importado no puede inyectar otros comandos
    public static IEnumerable<Filter> Parse(string text) =>
        Regex.Matches(text, @"ON (PK|LSC|HSC) Fc ([\d.]+) Hz Gain (-?[\d.]+) dB(?: Q ([\d.]+))?")
        .Take(20).Select(m => new Filter(m.Groups[1].Value,
            Math.Clamp(Num(m.Groups[2].Value), 20, 20000),
            Math.Clamp(Num(m.Groups[3].Value), -12, 12),
            m.Groups[4].Success ? Math.Clamp(Num(m.Groups[4].Value), 0.1, 10) : 0.7));

    static double Num(string s) => double.TryParse(s, CultureInfo.InvariantCulture, out var v) ? v : 1;

    public static List<Filter> Combine(Profile p)
    {
        var list = Parse(p.AutoEq).ToList();                       // capa base
        list.AddRange([new("LSC",105,p.Cal[0],0.7), new("PK",1500,p.Cal[1],0.8), new("HSC",6000,p.Cal[2],0.7)]);
        if (p.Style == "Personalizado")                            // capa de estilo
        {
            double[] f = [60, 250, 1000, 4000, 12000];
            for (int i = 0; i < 5; i++) list.Add(new("PK", f[i], p.Custom[i], 1));
        }
        else list.AddRange(Presets.GetValueOrDefault(p.Style, []));
        return list;
    }

    // Respuesta en dB de la cascada (fórmulas biquad RBJ, 48 kHz)
    public static double Response(IEnumerable<Filter> filters, double freq)
    {
        double total = 0, w = 2 * Math.PI * freq / 48000;
        foreach (var x in filters)
        {
            double A = Math.Pow(10, x.G / 40), w0 = 2 * Math.PI * x.F / 48000,
                c = Math.Cos(w0), al = Math.Sin(w0) / (2 * x.Q), s = 2 * Math.Sqrt(A) * al;
            double sg = x.Type == "LSC" ? 1 : -1;
            var (b0, b1, b2, a0, a1, a2) = x.Type == "PK"
                ? (1 + al * A, -2 * c, 1 - al * A, 1 + al / A, -2 * c, 1 - al / A)
                : (A * (A + 1 - sg * (A - 1) * c + s), sg * 2 * A * (A - 1 - sg * (A + 1) * c),
                   A * (A + 1 - sg * (A - 1) * c - s), A + 1 + sg * (A - 1) * c + s,
                   sg * -2 * (A - 1 + sg * (A + 1) * c), A + 1 + sg * (A - 1) * c - s);
            double Mag(double p, double q, double r) => Math.Pow(p + q * Math.Cos(w) + r * Math.Cos(2 * w), 2)
                + Math.Pow(q * Math.Sin(w) + r * Math.Sin(2 * w), 2);
            total += 10 * Math.Log10(Mag(b0, b1, b2) / Mag(a0, a1, a2));
        }
        return total;
    }

    public static string WriteApo(string deviceId, Profile p)
    {
        var dir = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\EqualizerAPO", "ConfigPath", null) as string;
        if (dir == null) return "Equalizer APO no está instalado";
        var filters = Combine(p);
        double peak = Enumerable.Range(0, 200).Max(i => Response(filters, 20 * Math.Pow(1000, i / 199.0)));
        var lines = new List<string> { "Device: " + deviceId[deviceId.LastIndexOf('{')..], $"Preamp: {-Math.Max(0, peak):0.0} dB" };
        lines.AddRange(filters.Select(x => $"Filter: ON {x.Type} Fc {x.F:0} Hz Gain {x.G:0.0} dB Q {x.Q:0.00}"));
        lines.Add("Device: all");
        File.WriteAllLines(Path.Combine(dir, "afinabt.txt"), lines);
        var main = Path.Combine(dir, "config.txt");
        if (!File.ReadAllText(main).Contains("afinabt.txt"))
        {
            File.Copy(main, main + ".bak", true);
            File.AppendAllText(main, "\r\nDevice: all\r\nInclude: afinabt.txt\r\n");
        }
        return "EQ aplicado";
    }
}
