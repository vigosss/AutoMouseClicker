using System.Windows.Controls;
using System.Windows;
using Ming_AutoClicker.ViewModels;

namespace Ming_AutoClicker.Views.AutoClick
{
    public partial class AutoClickView : UserControl
    {
        public AutoClickView()
        {
            InitializeComponent();
        }

        private void OnOptions(object sender, RoutedEventArgs e)
        {
            if (DataContext is not AutoClickViewModel { IsRunning: false, IsEditingOptions: false } vm) return;
            vm.IsEditingOptions = true;
            try
            {
                var dialog = new AutoClickOptionsWindow(vm.Options, vm) { Owner = Window.GetWindow(this) };
                if (dialog.ShowDialog() == true) vm.ApplyOptions(dialog.Options);
            }
            finally { vm.IsEditingOptions = false; }
        }
    }
}
