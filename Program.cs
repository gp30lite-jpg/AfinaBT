using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var one = new Mutex(true, @"Local\AfinaBT", out bool first);
        if (!first) return;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

class MainForm : Form
{
    readonly MMDeviceEnumerator _devices = new();
    readonly Label _info = new() { AutoSize = true, Text = "Conecta tus audífonos Bluetooth" };
    readonly ComboBox _style = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    readonly CheckBox _live = new() { Text = "Espectro en vivo", Checked = true, AutoSize = true };
    readonly PictureBox _view = new() { Width = 470, Height = 140, BackColor = Color.Black };
    readonly List<TrackBar> _bars = new();
    readonly System.Windows.Forms.Timer _scan = new() { Interval = 3000 }, _draw = new() { Interval = 50 };
    readonly float[] _spectrum = new float[48];
    readonly Complex[] _fft = new Complex[2048];
    readonly string _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AfinaBT");
    WasapiLoopbackCapture? _capture;
    Profile _profile = new();
    string? _id;
    bool _loading, _exit;
    int _pos;

    public MainForm()
    {
        Text = "AfinaBT"; ClientSize = new(510, 700); Directory.CreateDirectory(_folder);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new(10) };
        Controls.Add(panel);
        panel.Controls.AddRange([_info, _view, _live, new Label { Text = "Estilo", AutoSize = true }, _style]);
        _style.Items.AddRange(Eq.Presets.Keys.ToArray<object>());
        string[] names = ["Calibrar graves", "Calibrar medios", "Calibrar agudos", "Personal 60 Hz", "Personal 250 Hz", "Personal 1 kHz", "Personal 4 kHz", "Personal 12 kHz"];
        foreach (var name in names)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            var bar = new TrackBar { Minimum = -8, Maximum = 8, Width = 320, AutoSize = false, Height = 30 };
            bar.ValueChanged += (_, _) => Changed();
            row.Controls.AddRange([new Label { Text = name, Width = 110 }, bar]);
            panel.Controls.Add(row); _bars.Add(bar);
        }
        Button Make(string text, Action action)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += (_, _) => { try { action(); } catch (Exception ex) { MessageBox.Show(ex.Message); } };
            return b;
        }
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([Make("Importar AutoEQ", ImportAutoEq), Make("Importar perfil", Import), Make("Exportar perfil", Export)]);
        var startup = new CheckBox { Text = "Iniciar con Windows", AutoSize = true };
        const string run = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run";
        startup.Checked = !string.IsNullOrEmpty(Microsoft.Win32.Registry.GetValue(run, "AfinaBT", "") as string);
        startup.CheckedChanged += (_, _) => Microsoft.Win32.Registry.SetValue(run, "AfinaBT", startup.Checked ? $"\"{Application.ExecutablePath}\"" : "");
        panel.Controls.AddRange([buttons, startup]);
        _style.SelectedIndexChanged += (_, _) => Changed();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Abrir", null, (_, _) => Restore());
        menu.Items.Add("Salir", null, (_, _) => { _exit = true; Close(); });
        var tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "AfinaBT", Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => Restore();
        FormClosing += (_, e) => { if (!_exit && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        FormClosed += (_, _) => { tray.Dispose(); StopCapture(); };
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };
        VisibleChanged += (_, _) => UpdateCapture();
        _live.CheckedChanged += (_, _) => UpdateCapture();
        _view.Paint += Draw;
        _draw.Tick += (_, _) => _view.Invalidate();
        _scan.Tick += (_, _) => Scan();
        _scan.Start(); Shown += (_, _) => Scan();
    }

    void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    string PathFor(string id) => Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..16] + ".json");

    static bool IsBluetooth(MMDevice d)
    {
        for (int i = 0; i < d.Properties.Count; i++)
            try { if (d.Properties[i].Value is string s && s.Contains("BTH")) return true; } catch { }
        return false;
    }

    void Scan()
    {
        try
        {
            var list = _devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Where(IsBluetooth).ToList();
            var def = _devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) ? _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID : "";
            var d = list.FirstOrDefault(x => x.ID == def) ?? list.FirstOrDefault();
            if (d == null) { _id = null; StopCapture(); _info.Text = "Conecta tus audífonos Bluetooth"; return; }
            var f = d.AudioClient.MixFormat;
            var (mode, score) = f.SampleRate <= 16000 || f.Channels < 2 ? ("Manos libres o mono: cierra apps que usen el micrófono", 25)
                : f.SampleRate < 44100 ? ("Estéreo limitado", 60) : ("Estéreo (probable A2DP)", 85);
            var status = "";
            if (_id != d.ID)
            {
                StopCapture(); _id = d.ID;
                var file = PathFor(d.ID);
                LoadProfile(File.Exists(file) ? Read(file) : new Profile());
                status = Apply();
                UpdateCapture();
            }
            _info.Text = $"{d.FriendlyName}\n{f.SampleRate} Hz, {f.Channels} canales | Puntaje {score}/100\n{mode}" + (status == "" ? "" : "\n" + status);
        }
        catch (Exception ex) { _info.Text = ex.Message; }
    }

    static Profile Read(string file)
    {
        var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(file));
        if (p?.Cal?.Length != 3 || p.Custom?.Length != 5 || p.AutoEq == null || p.Style == null || !Eq.Presets.ContainsKey(p.Style))
            throw new InvalidDataException("Perfil no válido: " + file);
        return p;
    }

    void LoadProfile(Profile p)
    {
        _loading = true; _profile = p;
        var values = p.Cal.Concat(p.Custom).ToArray();
        for (int i = 0; i < 8; i++) _bars[i].Value = Math.Clamp(values[i], -8, 8);
        _style.SelectedItem = p.Style;
        _loading = false;
    }

    void Changed()
    {
        if (_loading || _id == null) return;
        _profile.Cal = _bars.Take(3).Select(b => b.Value).ToArray();
        _profile.Custom = _bars.Skip(3).Select(b => b.Value).ToArray();
        _profile.Style = (string)_style.SelectedItem!;
        Apply();
    }

    string Apply()
    {
        if (_id == null) return "";
        try
        {
            File.WriteAllText(PathFor(_id), JsonSerializer.Serialize(_profile));
            return Eq.WriteApo(_id, _profile);
        }
        catch (Exception ex) { return "No se pudo aplicar: " + ex.Message; }
    }

    void ImportAutoEq()
    {
        using var d = new OpenFileDialog { Filter = "AutoEQ ParametricEQ|*.txt" };
        if (_id == null || d.ShowDialog() != DialogResult.OK) return;
        var text = File.ReadAllText(d.FileName);
        if (!Eq.Parse(text).Any()) throw new InvalidDataException("El archivo no tiene filtros reconocibles");
        _profile.AutoEq = text; _profile.Cal = new int[3];
        LoadProfile(_profile); MessageBox.Show(Apply());
    }

    void Import()
    {
        using var d = new OpenFileDialog { Filter = "Perfil|*.json" };
        if (_id == null || d.ShowDialog() != DialogResult.OK) return;
        LoadProfile(Read(d.FileName)); MessageBox.Show(Apply());
    }

    void Export()
    {
        using var d = new SaveFileDialog { Filter = "Perfil|*.json", FileName = "perfil.json" };
        if (d.ShowDialog() == DialogResult.OK) File.WriteAllText(d.FileName, JsonSerializer.Serialize(_profile));
    }

    void UpdateCapture()
    {
        if (!Visible || !_live.Checked || _id == null) { StopCapture(); return; }
        if (_capture != null) return;
        try
        {
            _capture = new WasapiLoopbackCapture(_devices.GetDevice(_id));
            var format = _capture.WaveFormat;
            _capture.DataAvailable += (_, e) =>
            {
                for (int i = 0; i + format.BlockAlign <= e.BytesRecorded; i += format.BlockAlign)
                {
                    _fft[_pos].X = (float)(BitConverter.ToSingle(e.Buffer, i) * FastFourierTransform.HammingWindow(_pos, 2048));
                    _fft[_pos].Y = 0;
                    if (++_pos < 2048) continue;
                    _pos = 0;
                    FastFourierTransform.FFT(true, 11, _fft);
                    for (int b = 0; b < 48; b++)
                    {
                        int k = Math.Clamp((int)(20 * Math.Pow(1000, b / 47.0) * 2048 / format.SampleRate), 1, 1023);
                        double db = 20 * Math.Log10(Math.Sqrt(_fft[k].X * _fft[k].X + _fft[k].Y * _fft[k].Y) + 1e-9);
                        _spectrum[b] = (float)Math.Clamp((db + 90) / 80, 0, 1);
                    }
                }
            };
            _capture.StartRecording(); _draw.Start();
        }
        catch { StopCapture(); }
    }

    void StopCapture()
    {
        _draw.Stop(); _capture?.Dispose(); _capture = null; _pos = 0;
        Array.Clear(_spectrum); _view.Invalidate();
    }

    void Draw(object? sender, PaintEventArgs e)
    {
        for (int b = 0; b < 48; b++)
            e.Graphics.FillRectangle(Brushes.SteelBlue, b * 9.8f, 140 - _spectrum[b] * 140, 8, _spectrum[b] * 140);
        var filters = Eq.Combine(_profile);   // línea naranja: curva de EQ (±18 dB)
        var points = Enumerable.Range(0, 48).Select(b => new PointF(b * 9.8f + 4,
            (float)(70 - Eq.Response(filters, 20 * Math.Pow(1000, b / 47.0)) * 70 / 18))).ToArray();
        e.Graphics.DrawLines(Pens.Orange, points);
    }
}
