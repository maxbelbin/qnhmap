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
        private readonly Func<Forecast[]> forecasts;
        private readonly Func<string> sourceStatus, mapStatus;
        private readonly Func<bool> checking;
        private Scene displayed;
        private Forecast[] displayedRows;
        private DateTime nextChange, lastTick;
        private string coverageText = "";

        internal DetailsWindow(Func<Scene> scene, Func<Forecast[]> forecasts, Func<string> sourceStatus, Func<bool> checking,
            Func<string> mapStatus, Action requestRefresh)
        {
            this.scene = scene;
            this.forecasts = forecasts;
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
            ClientSize = new Size(620,510 + Font.Height + 6);

            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6,
                Padding = new Padding(10), BackColor = BackColor };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute,Font.Height * 4 + 12));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute,Font.Height * 4 + 10));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(panel);

            coverage.Dock = DockStyle.Fill;
            coverage.TextAlign = ContentAlignment.MiddleLeft;
            coverage.Font = Font;
            panel.Controls.Add(coverage,0,0);
            refresh.Text = "Refresh now";
            refresh.AutoSize = true;
            refresh.MinimumSize = new Size(108,28);
            refresh.Click += (s,e) => { requestRefresh(); UpdateView(); };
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
            var feedback = new TextLabel(false) { Text = "Feedback is appreciated. Message Max on Discord at @maxyifl.",
                Font = Font, AutoSize = true, Margin = new Padding(2,6,2,0) };
            panel.Controls.Add(feedback,0,5);
            panel.SetColumnSpan(feedback,2);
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
            var rows = forecasts();
            if (!ReferenceEquals(current,displayed) || !ReferenceEquals(rows,displayedRows) ||
                now >= nextChange || now < lastTick)
            {
                displayed = current;
                displayedRows = rows;
                nextChange = Bulletin.NextTransition(rows,now,DateTime.MaxValue);
                UpdateGrid(current,rows,now);
            }
            lastTick = now;
            coverage.Text = coverageText + "   |   PC UTC " + now.ToString("HH:mm:ss",CultureInfo.InvariantCulture);
            string status = sourceStatus() + Environment.NewLine + mapStatus() + ". Checks every 30 minutes, or 5 minutes with missing QNHs.";
            if (source.Text != status) source.Text = status;
            bool busy = checking();
            refresh.Enabled = !busy;
            refresh.Text = busy ? "Checking..." : "Refresh now";
        }

        private void UpdateGrid(Scene current, Forecast[] rows, DateTime now)
        {
            var selected = Bulletin.CurrentOrUpcoming(rows,now);
            var mapped = current.Areas.ToLookup(a => a.Zone.Number);
            var areas = (current.Areas.Length == 0 ? selected.Keys.AsEnumerable() : mapped.Select(g => g.Key))
                .OrderBy(n => n).ToArray();
            int currentCount = 0;
            // Keep the same row objects across bulletins to preserve focus and scroll.
            while (grid.Rows.Count > areas.Length) grid.Rows.RemoveAt(grid.Rows.Count-1);
            for (int i = 0; i < areas.Length; i++)
            {
                int number = areas[i];
                Forecast f;
                selected.TryGetValue(number,out f);
                var view = mapped[number].FirstOrDefault();
                string value = "NO DATA";
                if (f != null && f.Current(now))
                {
                    currentCount++;
                    value = view != null && AreaQnhPlugin.SameForecast(view.Forecast,f) ? Summary(view) : f.Text;
                }
                else if (f != null) value = "UPCOMING";
                if (i == grid.Rows.Count) grid.Rows.Add();
                var row = grid.Rows[i];
                row.Tag = f;
                row.SetValues(number,value,f == null ? "" : ShortUtc(f.Start),f == null ? "" : ShortUtc(f.End));
            }
            coverageText = currentCount + " / " + areas.Length + " areas current";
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
            var row = grid.CurrentRow;
            string text = "";
            if (row != null && row.Cells[0].Value is int)
            {
                int number = (int)row.Cells[0].Value;
                var f = row.Tag as Forecast;
                text = "Area " + number;
                if (f == null || f.End <= now) text += "   No current forecast.";
                else
                {
                    text += f.Current(now) ? "   Issued " + AreaQnhPlugin.Utc(f.Issued) :
                        "   Upcoming from " + AreaQnhPlugin.Utc(f.EffectiveFrom);
                    text += Environment.NewLine + f.Text;
                    var view = displayed?.Areas.FirstOrDefault(a => a.Zone.Number == number);
                    if (view != null && AreaQnhPlugin.SameForecast(view.Forecast,f) && view.Drawing.Note != null)
                        text += Environment.NewLine + view.Drawing.Note;
                }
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
