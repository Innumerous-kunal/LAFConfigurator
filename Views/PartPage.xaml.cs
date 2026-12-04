using System.Windows;
using System.Windows.Controls;
using System;
using System.Windows.Input;
using System.Globalization;
using LAFConfigurator.ViewModels;

namespace LAFConfigurator.Views
{
    public partial class PartPage : Page
    {
        private static PartPageViewModel _viewModel;

        public PartPage()
        {
            InitializeComponent();

            if (_viewModel == null)
                _viewModel = new PartPageViewModel();

            DataContext = _viewModel;
        }

        public static PartPageViewModel GetViewModel()
        {
            return _viewModel;
        }

        public static PartPageViewModel ViewModel
        {
            get => _viewModel;
        }


        private void PartPage_Loaded(object sender, RoutedEventArgs e)
        {
            _viewModel.LoadAvailableVialSizes();

            _viewModel.ApplyModelVialRestrictions();

            if (DataContext is PartPageViewModel vm)
            {
                vm.RefreshSummary();
            }
        }

        // Single click into a numeric vial cell focuses the TextBox instead of only
        // selecting the DataGridCell, so the operator no longer has to click twice to
        // start typing (notably on unlocked "Non Standard" rows).
        private void CellTextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is TextBox tb && !tb.IsKeyboardFocusWithin)
            {
                tb.Focus();
                e.Handled = true;
            }
        }

        private void CellTextBox_GotKeyboardFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb)
                tb.SelectAll();
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // Save the WHOLE configuration (spec fields + vial table) via MainWindow, exactly like
            // the Config page. The ViewModel's own SaveCommand was a stub that only showed a
            // "saved" message and wrote nothing - which is why this button did nothing. Falls back
            // to that command only if the page is somehow not hosted in MainWindow.
            var main = Window.GetWindow(this) as LAFConfigurator.MainWindow;
            if (main != null)
                main.SaveProgress();
            else
                _viewModel?.SaveCommand?.Execute(null);
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            var window = Window.GetWindow(this);

            if (window != null)
            {
                var tab = window.FindName("MainTabControl") as TabControl;

                if (tab != null)
                {
                    tab.SelectedIndex = 0;
                }
            }
        }
        

    
    }
}