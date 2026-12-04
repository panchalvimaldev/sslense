using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SSLense.Gui.ViewModels;

namespace SSLense.Gui.Views;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();

        // Back at the table, the keyboard is where it was.
        IsVisibleChanged += (_, _) => FocusTableWhenShown();
        DataContextChanged += (_, args) =>
        {
            if (args.NewValue is DashboardViewModel model)
            {
                model.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(DashboardViewModel.ShowOverview)) FocusTableWhenShown();
                };
            }
        };
    }

    /// <summary>
    /// A click opens the certificate. Choosing a row with the arrow keys only moves the selection, so the keyboard can go
    /// down the table without leaving it; Enter opens the selected one.
    /// </summary>
    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridRow { Item: CertificateRowViewModel row }) Open(row);
    }

    private void OnTableKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && CertificateTable.SelectedItem is CertificateRowViewModel row)
        {
            Open(row);
            e.Handled = true;
        }
    }

    private void Open(CertificateRowViewModel row)
    {
        if (DataContext is DashboardViewModel model) model.SelectCommand.Execute(row);
    }

    private void FocusTableWhenShown()
    {
        if (DataContext is not DashboardViewModel { ShowOverview: true } || !IsVisible) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (CertificateTable.IsVisible && CertificateTable.SelectedItem is { } item &&
                CertificateTable.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow container)
            {
                container.Focus();
            }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }
}
