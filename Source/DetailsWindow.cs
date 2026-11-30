using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using vatsys;

namespace AreaQNH
{
    internal sealed class DetailsWindow : BaseForm
    {
        private readonly TextLabel coverage = new TextLabel(false);
        private readonly TextField source = new TextField();
        private readonly DataGridView grid = new DataGridView();
        private readonly TextField bulletin = new TextField();
        private readonly GenericButton refresh = new GenericButton();
        private readonly Timer clock = new Timer();
        private readonly Func<Scene> scene;
        private readonly Func<string> sourceStatus, mapStatus;
        private readonly Func<bool> checking;
        private Scene displayed;
        private DateTime earliestExpiry;

        internal DetailsWindow(Func<Scene> scene, Func<string> sourceStatus, Func<bool> checking,
            Func<string> mapStatus, Action requestRefresh)
        {
            this.scene = scene;
            this.sourceStatus = sourceStatus;
            this.mapStatus = mapStatus;
            this.checking = checking;
            Text = "Area QNH details  v" + typeof(AreaQnhPlugin).Assembly.GetName().Version.ToString(3);
            Name = "AreaQNHDetails";
            Font = MMI.eurofont_winsml;
            BackColor = Colours.GetColour(Colours.Identities.WindowBackground);
            ForeColor = Colours.GetColour(Colours.Identities.GenericText);
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            Resizeable = false;
            HasCloseButton = true;
            HasMinimizeButton = HasMaximizeButton = HasSendBackButton = MiddleClickClose = false;
            HideOnClose = false;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(620,510);

            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5,
                Padding = new Padding(10), BackColor = BackColor };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute,Font.Height * 4 + 12));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute,Font.Height * 4 + 10));
            Controls.Add(panel);

            coverage.Dock = DockStyle.Fill;
            coverage.TextAlign = ContentAlignment.MiddleLeft;
            coverage.Font = Font;
            panel.Controls.Add(coverage,0,0);
            refresh.Text = "Refresh now";
            refresh.AutoSize = true;
            refresh.MinimumSize = new Size(108,28);
            refresh.Click += (s,e) => requestRefresh();
            panel.Controls.Add(refresh,1,0);

            ConfigureField(source);
            source.AccessibleName = "Forecast source and refresh status";
            panel.Controls.Add(source,0,1);
            panel.SetColumnSpan(source,2);

            ConfigureGrid();
            panel.Controls.Add(grid,0,2);
            panel.SetColumnSpan(grid,2);
            var title = new TextLabel(false) { Text = "Selected area bulletin", Font = Font,
                AutoSize = true, Margin = new Padding(2,8,2,2) };
            panel.Controls.Add(title,0,3);
            ConfigureField(bulletin);
            bulletin.AccessibleName = "Selected area bulletin";
            panel.Controls.Add(bulletin,0,4);
            panel.SetColumnSpan(bulletin,2);
            grid.SelectionChanged += (s,e) => UpdateBulletin(DateTime.UtcNow);
            clock.Interval = 500;
            clock.Tick += (s,e) => UpdateView();
            UpdateView();
            clock.Start();
        }

        private void ConfigureField(TextField field)
        {
            field.Font = Font;
            field.Dock = DockStyle.Fill;
            field.Multiline = true;
            field.ReadOnly = true;
            field.WordWrap = true;
            field.ScrollBars = ScrollBars.Vertical;
        }

        private void ConfigureGrid()
        {
            var selected = Colours.GetColour(Colours.Identities.WindowButtonSelected);
            var text = Colours.GetColour(Colours.Identities.InteractiveText);
            grid.AccessibleName = "Area QNH forecasts";
            grid.Dock = DockStyle.Fill;
            grid.ReadOnly = true;
            grid.MultiSelect = grid.RowHeadersVisible = grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.BackgroundColor = BackColor;
            grid.GridColor = Colours.GetColour(Colours.Identities.ListSeparator);
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.DefaultCellStyle = new DataGridViewCellStyle { Font = Font, BackColor = BackColor,
                ForeColor = text, SelectionBackColor = selected, SelectionForeColor = text,
                Padding = new Padding(3,0,3,0) };
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle(grid.DefaultCellStyle) {
                ForeColor = ForeColor, SelectionBackColor = BackColor, SelectionForeColor = ForeColor };
            grid.RowTemplate.Height = Font.Height + 6;
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Area", FillWeight = 13,
                SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "QNH (hPa)", FillWeight = 43,
                SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "From (UTC)", FillWeight = 22,
                SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Until (UTC)", FillWeight = 22,
                SortMode = DataGridViewColumnSortMode.NotSortable });
        }

        private void UpdateView()
        {
            var now = DateTime.UtcNow;
            var current = scene();
            int count = current.Areas.Count(a => a.Forecast != null && a.Forecast.Current(now));
            coverage.Text = count + " / " + current.Areas.Length + " areas current";
            string status = sourceStatus() + Environment.NewLine + mapStatus() + ". Automatic checks every 30 minutes.";
            if (source.Text != status) source.Text = status;
            refresh.Enabled = !checking();

            if (ReferenceEquals(current,displayed) && now < earliestExpiry) return;
            displayed = current;
            earliestExpiry = current.Areas.Where(a => a.Forecast != null && a.Forecast.Current(now))
                .Select(a => a.Forecast.End).DefaultIfEmpty(DateTime.MaxValue).Min();
            var areas = current.Areas.OrderBy(a => a.Zone.Number).ToArray();
            // Keep the same row objects across bulletins to preserve focus and scroll.
            while (grid.Rows.Count > areas.Length) grid.Rows.RemoveAt(grid.Rows.Count-1);
            for (int i = 0; i < areas.Length; i++)
            {
                var a = areas[i];
                bool valid = a.Forecast != null && a.Forecast.Current(now);
                if (i == grid.Rows.Count) grid.Rows.Add();
                var row = grid.Rows[i];
                row.Tag = a;
                row.SetValues(a.Zone.Number,valid ? Summary(a) : "NO DATA",
                    valid ? ShortUtc(a.Forecast.Start) : "",valid ? ShortUtc(a.Forecast.End) : "");
            }
            UpdateBulletin(now);
        }

        internal static string Summary(ZoneView area)
        {
            var drawing = area.Drawing;
            if (drawing.Caption.StartsWith("SPLIT ",StringComparison.Ordinal))
                return drawing.Caption.Substring(6);
            if (drawing.Labels.Count == 0) return drawing.Caption;
            var values = drawing.Caption.Split('/').Concat(drawing.Labels.Select(label => label.Value)).Distinct();
            return string.Join(" / ",values);
        }

        private static string ShortUtc(DateTime time)
        {
            return time.ToString("dd MMM HH:mm",CultureInfo.InvariantCulture);
        }

        private void UpdateBulletin(DateTime now)
        {
            var area = grid.CurrentRow == null ? null : grid.CurrentRow.Tag as ZoneView;
            string text = "";
            if (area != null)
            {
                var f = area.Forecast;
                string heading = "Area " + area.Zone.Number;
                text = f == null || !f.Current(now) ? heading + "   No current forecast." :
                    heading + "   Issued " + AreaQnhPlugin.Utc(f.Issued) + Environment.NewLine + f.Text;
                if (f != null && f.Current(now) && area.Drawing.Note != null)
                    text += Environment.NewLine + area.Drawing.Note;
            }
            if (bulletin.Text != text) bulletin.Text = text;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && clock != null) clock.Dispose();
            base.Dispose(disposing);
        }
    }
}
