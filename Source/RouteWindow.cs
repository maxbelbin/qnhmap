using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using vatsys;

namespace AreaQNH
{
    internal sealed class RouteWindow : QnhWindow
    {
        private readonly TextLabel status = new TextLabel(false);
        private readonly DataGridView grid = new DataGridView();
        private readonly TextField bulletin = new TextField();
        private readonly Timer clock = new Timer();
        private readonly Func<Scene> scene;
        private readonly Func<Forecast[]> forecasts;
        private readonly Func<AircraftRoute> selection;
        private readonly Func<string,Coordinate,Point?> resolve;
        private Scene displayed;
        private Forecast[] displayedRows;
        private RouteQnh lookup;
        private string callsign;

        internal RouteWindow(Func<Scene> scene, Func<Forecast[]> forecasts, Func<AircraftRoute> selection,
            Func<string,Coordinate,Point?> resolve)
        {
            this.scene = scene;
            this.forecasts = forecasts;
            this.selection = selection;
            this.resolve = resolve;
            Name = "AreaQNHRoute";
            Text = "QNH along route";
            ClientSize = new Size(700,360);
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(8) };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute,Font.Height*4+8));
            Controls.Add(panel);
            status.Font = Font;
            status.AutoSize = true;
            status.Margin = new Padding(2,3,2,7);
            panel.Controls.Add(status,0,0);
            StyleGrid(grid);
            grid.AccessibleName = "QNH changes along remaining route";
            Column("Towards",24); Column("Distance (NM)",20); Column("ETA (UTC)",24);
            Column("Area",10); Column("QNH (hPa)",30);
            panel.Controls.Add(grid,0,1);
            ConfigureField(bulletin);
            bulletin.AccessibleName = "Bulletin at the selected crossing";
            panel.Controls.Add(bulletin,0,2);
            grid.CurrentCellChanged += (s,e) => ShowBulletin();
            clock.Interval = 2000;
            clock.Tick += (s,e) => UpdateView();
            UpdateView();
            clock.Start();
        }

        private void Column(string header, int weight)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=header, FillWeight=weight,
                SortMode=DataGridViewColumnSortMode.NotSortable });
        }

        internal void UpdateView()
        {
            try
            {
                var flight = selection();
                var map = scene();
                var rows = forecasts();
                if (map != displayed || rows != displayedRows)
                {
                    lookup = new RouteQnh(map,rows,resolve);
                    displayed = map;
                    displayedRows = rows;
                }
                var crossings = lookup.Trace(flight,DateTime.UtcNow);
                string label = flight.Status;
                if (flight.Position != null && map.Areas.Length == 0) label = "Waiting for the profile’s QNH_AREA map.";
                status.Text = string.Join("   ",Array.FindAll(new[] {flight.Callsign,label},s => !string.IsNullOrEmpty(s)));
                if (callsign != flight.Callsign) { grid.Rows.Clear(); callsign = flight.Callsign; }
                while (grid.Rows.Count > crossings.Count) grid.Rows.RemoveAt(grid.Rows.Count-1);
                for (int i=0; i<crossings.Count; i++)
                {
                    var crossing = crossings[i];
                    if (grid.Rows.Count == i) grid.Rows.Add();
                    var row = grid.Rows[i];
                    row.Tag = crossing.Bulletin;
                    row.SetValues(crossing.ToFix,crossing.Distance.ToString("0.0",CultureInfo.InvariantCulture),
                        crossing.Eta?.ToString("dd MMM HH:mm'Z'",CultureInfo.InvariantCulture) ?? "Unknown",
                        crossing.Area?.ToString(CultureInfo.InvariantCulture),crossing.Qnh);
                }
                ShowBulletin();
            }
            catch (Exception e)
            {
                grid.Rows.Clear();
                bulletin.Text = "";
                status.Text = "Route unavailable. " + e.GetBaseException().Message;
            }
        }

        private void ShowBulletin()
        {
            var f = grid.CurrentRow?.Tag as Forecast;
            var text = f == null ? "" : "Area " + f.Area + "   Valid " + AreaQnhPlugin.Utc(f.Start) + " to " +
                AreaQnhPlugin.Utc(f.End) + "   Issued " + AreaQnhPlugin.Utc(f.Issued) + Environment.NewLine + f.Text;
            if (bulletin.Text != text) bulletin.Text = text;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && clock != null) clock.Dispose();
            base.Dispose(disposing);
        }
    }
}
