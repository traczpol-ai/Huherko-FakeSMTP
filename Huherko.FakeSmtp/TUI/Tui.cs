using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Drawing;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Huherko.FakeSmtp.TUI
{
    /// <summary>
    /// Wspólne pomocniki TUI dla Terminal.Gui 2 (model instancyjny <see cref="IApplication"/>).
    /// Zbierają w jednym miejscu wzorce, które w Terminal.Gui 1 były statyczne
    /// (Application.Run/RequestStop, MessageBox.Query, Button.Clicked itd.).
    /// </summary>
    internal static class Tui
    {
        /// <summary>Instancja aplikacji Terminal.Gui utworzona w <see cref="TerminalGuiApp.Run"/>.</summary>
        public static IApplication App { get; set; }

        /// <summary>Pyta użytkownika; zwraca indeks przycisku albo -1 po Esc.</summary>
        public static int Query(string title, string message, params string[] buttons)
            => MessageBox.Query(App, title, message, buttons) ?? -1;

        /// <summary>Okno błędu; zwraca indeks przycisku albo -1 po Esc.</summary>
        public static int ErrorQuery(string title, string message, params string[] buttons)
            => MessageBox.ErrorQuery(App, title, message, buttons) ?? -1;

        /// <summary>Uruchamia okno modalnie i zwalnia je po zamknięciu.</summary>
        public static void RunModal(IRunnable runnable)
        {
            try
            {
                App.Run(runnable);
            }
            finally
            {
                (runnable as IDisposable)?.Dispose();
            }
        }

        /// <summary>Zamyka najwyższe uruchomione okno (odpowiednik Application.RequestStop() z v1).</summary>
        public static void Stop() => App.RequestStop();

        public static Dialog Dialog(string title, int width, int height)
            => new Dialog { Title = title, Width = width, Height = height };

        public static Button Button(string text) => new Button { Text = text };

        public static Label Label(string text) => new Label { Text = text };

        public static TextField Field(string text = "") => new TextField { Text = text };

        public static CheckBox Check(string text) => new CheckBox { Text = text };

        /// <summary>
        /// Podpina akcję pod naciśnięcie przycisku. Zdarzenie jest oznaczane jako obsłużone,
        /// żeby Dialog nie zamykał się sam po kliknięciu (zachowanie jak w v1).
        /// </summary>
        public static T OnClick<T>(this T view, Action action) where T : View
        {
            view.Accepting += (_, e) =>
            {
                e.Handled = true;
                action();
            };
            return view;
        }

        public static bool IsChecked(this CheckBox checkBox) => checkBox.Value == CheckState.Checked;

        public static void SetChecked(this CheckBox checkBox, bool value)
            => checkBox.Value = value ? CheckState.Checked : CheckState.UnChecked;

        public static void SetList(this ListView listView, IEnumerable<string> items)
            => listView.SetSource(new ObservableCollection<string>(items));

        /// <summary>Indeks zaznaczonego elementu listy albo -1.</summary>
        public static int SelectedIndex(this ListView listView) => listView.SelectedItem ?? -1;

        public static void SetTable(this TableView tableView, DataTable table)
            => tableView.Table = new DataTableSource(table);

        /// <summary>Wiersz zaznaczonej komórki albo -1.</summary>
        public static int SelectedRow(this TableView tableView) => tableView.Value?.SelectedCell.Y ?? -1;

        public static void SelectRow(this TableView tableView, int row)
            => tableView.Value = new TableSelection(new Point(tableView.Value?.SelectedCell.X ?? 0, row));

        /// <summary>Wywołuje akcję po zmianie zaznaczonego wiersza tabeli.</summary>
        public static void OnSelectedRowChanged(this TableView tableView, Action<int> action)
            => tableView.ValueChanged += (_, e) => action(e.NewValue?.SelectedCell.Y ?? -1);

        /// <summary>Wywołuje akcję po Delete albo Backspace.</summary>
        public static void OnDeleteKey(this View view, Action action)
            => view.KeyDown += (_, key) =>
            {
                if (key == Key.Delete || key == Key.Backspace)
                {
                    action();
                    key.Handled = true;
                }
            };
    }
}
