using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using SpineSkia;
using SpineSkia.WinForms;

namespace SpineSkia.Demo
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            ApplicationConfiguration.Initialize();

            int snapshotIndex = Array.IndexOf(args, "--snapshot");
            if (snapshotIndex >= 0 && snapshotIndex + 1 < args.Length)
            {
                RunSnapshot(args[snapshotIndex + 1]);
                return;
            }

            Application.Run(new DemoForm());
        }

        private static void RunSnapshot(string outputPath)
        {
            try
            {
                using (var form = new DemoForm())
                {
                    form.Show();
                    Application.DoEvents();
                    form.TakeSnapshot(outputPath);
                    form.Close();
                }
            }
            catch (Exception ex)
            {
                File.WriteAllText(outputPath + ".error.txt", ex.ToString());
            }
        }
    }

    internal sealed class DemoForm : Form
    {
        private readonly SpineView _view = new SpineView { Dock = DockStyle.Fill };
        private readonly ComboBox _animations = new ComboBox { Width = 180, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox _modes = new ComboBox { Width = 130, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CheckBox _paused = new CheckBox { Text = "暂停", AutoSize = true };
        private readonly NumericUpDown _speed = new NumericUpDown { Minimum = 0, Maximum = 4, Increment = 0.1M, Value = 1, Width = 60, DecimalPlaces = 1 };
        private readonly Label _status = new Label { AutoSize = true, ForeColor = Color.Gainsboro, Text = "把 .skel 文件拖进来，或点「打开模型」" };
        private readonly Label _fps = new Label { AutoSize = true, ForeColor = Color.Gainsboro, Text = "0 fps" };
        private DateTime _lastFrame = DateTime.UtcNow;
        private int _frames;

        public DemoForm()
        {
            Text = "SpineSkia.WinForms · Demo";
            Width = 900;
            Height = 700;
            BackColor = Color.FromArgb(30, 30, 38);
            AllowDrop = true;

            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 44,
                Padding = new Padding(8, 8, 8, 0),
                BackColor = Color.FromArgb(24, 24, 30),
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
            };

            var open = new Button { Text = "打开模型", Width = 90, Height = 26 };
            open.Click += (s, e) => OpenModel();

            _modes.Items.AddRange(new object[] { "三角形", "仿射(原版)" });
            _modes.SelectedIndex = 0;
            _modes.SelectedIndexChanged += (s, e) => _view.Mode = _modes.SelectedIndex == 0 ? DrawMode.Triangles : DrawMode.Affine;

            _animations.SelectedIndexChanged += (s, e) =>
            {
                if (_view.Renderer != null && _animations.SelectedItem is string name)
                    _view.Renderer.SetAnimation(name);
            };

            _paused.CheckedChanged += (s, e) => _view.Paused = _paused.Checked;
            _speed.ValueChanged += (s, e) => _view.AnimationSpeed = (float)_speed.Value;

            bar.Controls.AddRange(new Control[]
            {
                open,
                new Label { Text = "动画", AutoSize = true, ForeColor = Color.Gainsboro, Margin = new Padding(10, 6, 0, 0) },
                _animations,
                new Label { Text = "速度", AutoSize = true, ForeColor = Color.Gainsboro, Margin = new Padding(10, 6, 0, 0) },
                _speed,
                new Label { Text = "绘制", AutoSize = true, ForeColor = Color.Gainsboro, Margin = new Padding(10, 6, 0, 0) },
                _modes,
                _paused,
                _status,
                _fps,
            });

            Controls.Add(_view);
            Controls.Add(bar);

            var sampleModel = Path.Combine(AppContext.BaseDirectory, "assets", "sample", "sample.json");
            if (File.Exists(sampleModel)) LoadModel(sampleModel);

            DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            DragDrop += (s, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                var skel = files?.FirstOrDefault(f => f.EndsWith(".skel", StringComparison.OrdinalIgnoreCase));
                if (skel != null) LoadModel(skel);
            };

            var timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (s, e) =>
            {
                _frames++;
                var now = DateTime.UtcNow;
                _fps.Text = $"{_frames / Math.Max(0.001, (now - _lastFrame).TotalSeconds):0} fps";
            };
            timer.Start();
        }

        private void OpenModel()
        {
            using (var dialog = new OpenFileDialog { Filter = "Spine 骨骼 (*.skel)|*.skel|所有文件 (*.*)|*.*" })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) LoadModel(dialog.FileName);
            }
        }

        /// <summary>截一帧控件画面（给 --snapshot 用）。</summary>
        public void TakeSnapshot(string outputPath)
        {
            if (_view.Renderer == null) return;
            _view.RenderNow();
            using (var bitmap = new Bitmap(Math.Max(1, _view.Width), Math.Max(1, _view.Height)))
            {
                _view.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                bitmap.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        private void LoadModel(string skeletonPath)
        {
            try
            {
                _view.Unload();
                _view.Load(skeletonPath);

                _animations.Items.Clear();
                foreach (var name in _view.Renderer.AnimationNames) _animations.Items.Add(name);
                if (_animations.Items.Count > 0)
                {
                    var current = _view.Renderer.AnimationName;
                    _animations.SelectedItem = current != null && _animations.Items.Contains(current)
                        ? current
                        : _animations.Items[0];
                }

                _status.Text = $"{Path.GetFileName(skeletonPath)} · {_view.Renderer.AnimationNames.Count} 个动画";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "加载失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
