using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using vatsys;

namespace AreaQNH
{
    internal sealed class DetailsWindow : QnhWindow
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
        private readonly WatchedAreas watches;
        private readonly Action redraw;
        private readonly CheckBox watchedOnly = new CheckBox();
        private WatchSnapshot displayedWatches;
        private bool filling;
        private string watchError;
        private Scene displayed;
        private Forecast[] displayedRows;
        private DateTime nextChange, lastTick;
        private string coverageText = "";

        internal DetailsWindow(Func<Scene> scene, Func<Forecast[]> forecasts, Func<string> sourceStatus, Func<bool> checking,
            Func<string> mapStatus, Action requestRefresh, WatchedAreas watches = null, Action redraw = null)
        {
            this.scene = scene;
            this.forecasts = forecasts;
            this.sourceStatus = sourceStatus;
            this.mapStatus = mapStatus;
            this.checking = checking;
            this.watches = watches ?? new WatchedAreas(null);
            this.redraw = redraw;
            Text = "Area QNH details  v" + typeof(AreaQnhPlugin).Assembly.GetName().Version.ToString(3);
            Name = "AreaQNHDetails";
            ClientSize = new Size(735,510 + Font.Height + 6);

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
            var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.Controls.Add(coverage,0,0);
            watchedOnly.Text = "Watched only";
            watchedOnly.AutoSize = true;
            watchedOnly.Anchor = AnchorStyles.Left;
            watchedOnly.CheckedChanged += (s,e) => { displayedWatches = null; UpdateView(); };
            toolbar.Controls.Add(watchedOnly,1,0);
            panel.Controls.Add(toolbar,0,0);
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
            grid.CurrentCellChanged += (s,e) => { if (!filling) UpdateBulletin(DateTime.UtcNow); };
            grid.CellContentClick += (s,e) => {
                if (e.RowIndex >= 0 && e.ColumnIndex == grid.Columns["Watch"].Index) ToggleWatch(grid.Rows[e.RowIndex]);
            };
            grid.KeyDown += (s,e) => {
                if (e.KeyCode != Keys.Space || grid.CurrentRow == null) return;
                e.Handled = e.SuppressKeyPress = true;
                ToggleWatch(grid.CurrentRow);
            };
            clock.Interval = 500;
            clock.Tick += (s,e) => UpdateView();
            UpdateView();
            clock.Start();
        }

        private void ConfigureGrid()
        {
            StyleGrid(grid);
            grid.AccessibleName = "Area QNH forecasts";
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Area", FillWeight = 13,
                SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "QNH (hPa)", FillWeight = 43,
                SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "From (UTC)", FillWeight = 22,
                SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Until (UTC)", FillWeight = 22,
                SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Watch", HeaderText = "Watch", DisplayIndex = 0,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Recent change", FillWeight = 31,
                SortMode = DataGridViewColumnSortMode.NotSortable });
        }

        private void UpdateView()
        {
            var now = DateTime.UtcNow;
            var current = scene();
            var rows = forecasts();
            var snapshot = watches.Snapshot;
            if (!ReferenceEquals(snapshot,displayedWatches) || !ReferenceEquals(current,displayed) || !ReferenceEquals(rows,displayedRows) ||
                now >= nextChange || now < lastTick)
            {
                displayedWatches = snapshot;
                displayed = current;
                displayedRows = rows;
                nextChange = Bulletin.NextTransition(rows,now,DateTime.MaxValue);
                foreach (var change in snapshot.Changes.Values)
                    if (change.Until > now && change.Until < nextChange) nextChange = change.Until;
                UpdateGrid(current,rows,now);
            }
            lastTick = now;
            coverage.Text = coverageText + "   |   PC UTC " + now.ToString("HH:mm:ss",CultureInfo.InvariantCulture);
            string status = sourceStatus() + Environment.NewLine + mapStatus() + ". Checks every 30 minutes, or 5 minutes with missing QNHs.";
            if (watchError != null) status += Environment.NewLine + watchError;
            if (source.Text != status) source.Text = status;
            bool busy = checking();
            refresh.Enabled = !busy;
            refresh.Text = busy ? "Checking..." : "Refresh now";
        }

        private void ToggleWatch(DataGridViewRow row)
        {
            if (!(row.Cells[0].Value is int number)) return;
            try
            {
                var now = DateTime.UtcNow;
                Bulletin.Active(forecasts(),now).TryGetValue(number,out var current);
                watches.Set(number,!watches.Snapshot.Areas.Contains(number),current,now);
                watchError = null;
                redraw?.Invoke();
            }
            catch (System.IO.IOException e) { watchError = "Could not save watched areas. " + e.Message; }
            catch (UnauthorizedAccessException e) { watchError = "Could not save watched areas. " + e.Message; }
            UpdateView();
        }

        private void UpdateGrid(Scene current, Forecast[] rows, DateTime now)
        {
            var selected = Bulletin.CurrentOrUpcoming(rows,now);
            var mapped = current.Areas.ToLookup(a => a.Zone.Number);
            var all = (current.Areas.Length == 0 ? selected.Keys.AsEnumerable() : mapped.Select(g => g.Key)).ToArray();
            var pins = displayedWatches.Areas;
            var areas = all.Concat(pins).Distinct().Where(n => !watchedOnly.Checked || pins.Contains(n))
                .OrderByDescending(n => pins.Contains(n)).ThenBy(n => n).ToArray();
            var selectedArea = grid.CurrentRow?.Cells[0].Value as int?;
            int currentCount = all.Count(n => selected.TryGetValue(n,out var f) && f.Current(now));
            coverageText = currentCount + " / " + all.Length + " areas current";
            filling = true;
            try
            {
                while (grid.Rows.Count > areas.Length) grid.Rows.RemoveAt(grid.Rows.Count-1);
                for (int i = 0; i < areas.Length; i++)
                {
                    int number = areas[i];
                    selected.TryGetValue(number,out var f);
                    var view = mapped[number].FirstOrDefault();
                    string value = "NO DATA";
                    var change = displayedWatches.Recent(number,now);
                    if (f != null && f.Current(now))
                        value = view != null && AreaQnhPlugin.SameForecast(view.Forecast,f) ? Summary(view) : f.Text;
                    else
                    {
                        change = null;
                        if (f != null) value = "UPCOMING";
                    }
                    if (i == grid.Rows.Count) grid.Rows.Add();
                    var row = grid.Rows[i];
                    row.Tag = f;
                    row.SetValues(number,value,f == null ? "" : ShortUtc(f.Start),f == null ? "" : ShortUtc(f.End),
                        pins.Contains(number),change?.Message);
                    var style = row.Cells[5].Style;
                    style.BackColor = change == null ? Color.Empty : Colours.GetColour(Colours.Identities.WindowWarning);
                    style.SelectionBackColor = style.BackColor;
                    style.SelectionForeColor = change == null ? Color.Empty : grid.DefaultCellStyle.ForeColor;
                }
                int index = selectedArea.HasValue ? Array.IndexOf(areas,selectedArea.Value) : -1;
                if (index >= 0 && grid.CurrentRow?.Index != index)
                    grid.CurrentCell = grid.Rows[index].Cells[grid.CurrentCell?.ColumnIndex ?? 0];
            }
            finally { filling = false; }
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
            string text = watchedOnly.Checked && grid.Rows.Count == 0 ? "Untick Watched only, then tick Watch beside an area." : "";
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
                    var change = f.Current(now) ? displayedWatches?.Recent(number,now) : null;
                    if (change != null) text += Environment.NewLine + "Previously: " + change.Before;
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
