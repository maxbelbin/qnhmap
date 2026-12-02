using System.Windows.Forms;
using vatsys;

namespace AreaQNH
{
    internal class QnhWindow : BaseForm
    {
        protected QnhWindow()
        {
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
        }

        protected void ConfigureField(TextField field)
        {
            field.Font = Font;
            field.Dock = DockStyle.Fill;
            field.Multiline = true;
            field.ReadOnly = true;
            field.WordWrap = true;
            field.ScrollBars = ScrollBars.Vertical;
        }

        protected void StyleGrid(DataGridView grid)
        {
            var selected = Colours.GetColour(Colours.Identities.WindowButtonSelected);
            var text = Colours.GetColour(Colours.Identities.InteractiveText);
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
                ForeColor = text, SelectionBackColor = selected, SelectionForeColor = Colours.GetColour(Colours.Identities.HighlightedText),
                Padding = new Padding(3,0,3,0) };
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle(grid.DefaultCellStyle) {
                ForeColor = ForeColor, SelectionBackColor = BackColor, SelectionForeColor = ForeColor };
            grid.RowTemplate.Height = Font.Height + 6;
        }
    }
}
