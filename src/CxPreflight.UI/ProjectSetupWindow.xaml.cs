using System.Windows;

namespace CxPreflight.UI
{
    public partial class ProjectSetupWindow : Window
    {
        private readonly ProjectSetupViewModel _vm;

        public ProjectSetupWindow(ProjectSetupViewModel vm)
        {
            InitializeComponent();
            _vm = vm;
            DataContext = vm;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_vm.Save()) DialogResult = true;
        }
    }
}
