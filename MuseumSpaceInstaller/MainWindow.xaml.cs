using MuseumSpaceInstaller.ViewModels;
using MuseumSpaceInstaller.Views;
using System.Windows;

namespace MuseumSpaceInstaller
{
    public partial class MainWindow : Window
    {
        private readonly InstallerViewModel _viewModel;

        public MainWindow()
        {
            InitializeComponent();
            _viewModel = new InstallerViewModel();
            DataContext = _viewModel;

            MainFrame.Navigate(new WelcomePage { DataContext = _viewModel });

            // Крестик во время установки не должен молча обрывать копирование файлов:
            // вместо закрытия спрашиваем то же подтверждение, что и у кнопки «Отмена»
            Closing += (s, e) =>
            {
                if (_viewModel.IsInstalling)
                {
                    e.Cancel = true;
                    _viewModel.CancelCommand.Execute(null);
                }
            };

            _viewModel.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(InstallerViewModel.CurrentStage))
                    UpdatePage();
            };
        }

        private void UpdatePage()
        {
            switch (_viewModel.CurrentStage)
            {
                case "Welcome":
                    MainFrame.Navigate(new WelcomePage { DataContext = _viewModel });
                    break;
                case "License":
                    MainFrame.Navigate(new LicensePage { DataContext = _viewModel });
                    break;
                case "PathSelection":
                    MainFrame.Navigate(new PathSelectionPage { DataContext = _viewModel });
                    break;
                case "Installing":
                case "Failed":
                    MainFrame.Navigate(new InstallPage { DataContext = _viewModel });
                    break;
                case "Finish":
                    MainFrame.Navigate(new FinishPage { DataContext = _viewModel });
                    break;
            }
        }
    }
}