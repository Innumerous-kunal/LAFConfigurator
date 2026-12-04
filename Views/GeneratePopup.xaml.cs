using System.Windows;
using LAFConfigurator.Models;

namespace LAFConfigurator.Views
{
    public partial class GeneratePopup : Window
    {
        public GenerationType SelectedType { get; private set; }

        public GeneratePopup()
        {
            InitializeComponent();

            RbMachine.IsChecked = true;
        }

        private void Yes_Click(object sender, RoutedEventArgs e)
        {
            if (RbMachine.IsChecked == true)
                SelectedType = GenerationType.OnlyMachine;

            else if (RbParts.IsChecked == true)
                SelectedType = GenerationType.OnlyChangeParts;

            else
                SelectedType = GenerationType.MachineWithChangeParts;

            DialogResult = true;
        }

        private void No_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}