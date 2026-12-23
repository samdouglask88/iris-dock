using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Navigation;

namespace Iris.Dock;

public partial class FirstRunWindow : Window
{
    public FirstRunWindow()
    {
        InitializeComponent();
        TermsText.Text = ReadDocument("TERMOS.txt");
        PrivacyText.Text = ReadDocument("PRIVACIDADE.txt");
        MitText.Text = ReadDocument("MIT.txt");
    }

    private static string ReadDocument(string fileName)
    {
        using var reader = new StreamReader(Application.GetResourceStream(
            new Uri($"pack://application:,,,/Legal/{fileName}", UriKind.Absolute)).Stream);
        return reader.ReadToEnd();
    }

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        if (AcceptTerms.IsChecked != true)
            return;
        if (FirstRunAcceptance.SaveCurrent())
            DialogResult = true;
        else
            ShowFeedback("O Íris não conseguiu salvar o aceite neste PC. Tente novamente ou escolha Sair.");
    }

    private void OnOpenLink(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            ShowFeedback($"Abra este endereço no navegador. {e.Uri.AbsoluteUri}");
        }
    }

    private void ShowFeedback(string message)
    {
        Feedback.Text = message;
        Feedback.Visibility = Visibility.Visible;
    }
}
