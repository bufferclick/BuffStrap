using Bloxstrap.UI.Elements.Base;
using Microsoft.Win32;
using System.Windows;

namespace Bloxstrap.UI.Elements.Dialogs
{
    /// <summary>Import and manage the launcher's music playlist.</summary>
    public partial class MusicWindow : WpfUiWindow
    {
        private List<string> _tracks = new();

        public MusicWindow()
        {
            InitializeComponent();

            Loaded += (_, _) => Refresh();
            Bloxstrap.Utility.MusicPlayer.Changed += OnMusicChanged;
            Closed += (_, _) => Bloxstrap.Utility.MusicPlayer.Changed -= OnMusicChanged;
        }

        private void OnMusicChanged(object? sender, EventArgs e) => Dispatcher.Invoke(Refresh);

        private void Refresh()
        {
            EnableBox.IsChecked = App.Settings.Prop.MusicEnabled;

            _tracks = Bloxstrap.Utility.MusicPlayer.Tracks().ToList();

            int selected = TrackList.SelectedIndex;

            TrackList.Items.Clear();
            foreach (string track in _tracks)
                TrackList.Items.Add(Path.GetFileNameWithoutExtension(track));

            if (selected >= 0 && selected < _tracks.Count)
                TrackList.SelectedIndex = selected;

            bool playing = Bloxstrap.Utility.MusicPlayer.IsPlaying && !Bloxstrap.Utility.MusicPlayer.IsPaused;
            PlayPauseButton.Content = playing ? "Pause" : "Play";

            string? error = Bloxstrap.Utility.MusicPlayer.LastError;
            string? current = Bloxstrap.Utility.MusicPlayer.CurrentName;

            NowPlayingText.Text = error is not null
                ? "Problem: " + error
                : current is not null ? "Playing: " + current : "Nothing playing";

            StatusText.Text = _tracks.Count == 0
                ? "No tracks yet. Add MP3, WAV, M4A or FLAC files."
                : $"{_tracks.Count} track(s).";
        }

        private void PlayPause_Click(object sender, RoutedEventArgs e)
        {
            if (_tracks.Count == 0)
            {
                StatusText.Text = "Add a track first.";
                return;
            }

            Bloxstrap.Utility.MusicPlayer.TogglePause();
            Refresh();
        }

        private void Next_Click(object sender, RoutedEventArgs e)
        {
            Bloxstrap.Utility.MusicPlayer.Next();
            Refresh();
        }

        private void Enable_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.Prop.MusicEnabled = EnableBox.IsChecked == true;
            App.Settings.Save();

            if (App.Settings.Prop.MusicEnabled)
                Bloxstrap.Utility.MusicPlayer.Start(TimeSpan.FromSeconds(1));
            else
                Bloxstrap.Utility.MusicPlayer.FadeOutAndStop(TimeSpan.FromSeconds(0.8));

            Refresh();
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Add music",
                Multiselect = true,
                Filter = "Audio files (*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac)|*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac|All files (*.*)|*.*"
            };

            if (dialog.ShowDialog() != true) return;

            int added = Bloxstrap.Utility.MusicPlayer.Import(dialog.FileNames);
            StatusText.Text = added == 0 ? "Those files were not usable audio." : $"Added {added} track(s).";
            Refresh();
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            int index = TrackList.SelectedIndex;
            if (index < 0 || index >= _tracks.Count) return;

            string track = _tracks[index];

            var confirm = Frontend.ShowMessageBox(
                "Remove \"" + Path.GetFileNameWithoutExtension(track) + "\" from the playlist and delete its copy in BuffStrap?",
                MessageBoxImage.Question, MessageBoxButton.YesNo);

            if (confirm != MessageBoxResult.Yes) return;

            Bloxstrap.Utility.MusicPlayer.Remove(track);
            Refresh();
        }

        private void Done_Click(object sender, RoutedEventArgs e) => Close();
    }
}
