using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using CxPreflight.Core;

namespace CxPreflight.UI
{
    public partial class PreflightPanel : UserControl
    {
        private static readonly Brush Empty = new SolidColorBrush(Color.FromRgb(0x4A, 0x2C, 0x2C));

        public PreflightPanel(IPreflightHost host)
        {
            InitializeComponent();
            ViewModel = new PanelViewModel(host);
            DataContext = ViewModel;
        }

        public PanelViewModel ViewModel { get; }

        /// <summary>
        /// Fill-by-type table: the id stays hidden, type and element count are read-only, and each
        /// parameter column takes its name from the caption, with its accepted values as the header
        /// tooltip and empty cells tinted.
        /// </summary>
        private void OnTypeGridColumn(object sender, DataGridAutoGeneratingColumnEventArgs e)
        {
            if (!(((DataGrid)sender).ItemsSource is DataView view)) return;
            DataColumn? col = view.Table?.Columns[e.PropertyName];
            if (col == null) return;
            if (col.ColumnName == "_id") { e.Cancel = true; return; }
            e.Column.Header = col.Caption;
            if (col.ColumnName == "Type" || col.ColumnName == "Count")
            {
                e.Column.IsReadOnly = true;
                return;
            }
            if (col.ExtendedProperties["accepted"] is string accepted)
                e.Column.HeaderStyle = new Style(typeof(DataGridColumnHeader), ((DataGrid)sender).ColumnHeaderStyle)
                {
                    Setters = { new Setter(ToolTipProperty, "Accepted: " + accepted) },
                };
            var style = new Style(typeof(DataGridCell));
            var trigger = new DataTrigger { Binding = new Binding(col.ColumnName), Value = "" };
            trigger.Setters.Add(new Setter(BackgroundProperty, Empty));
            style.Triggers.Add(trigger);
            e.Column.CellStyle = style;
        }
    }
}
