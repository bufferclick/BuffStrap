using Bloxstrap.UI.Elements.Base;
using Bloxstrap.Utility;
using Microsoft.Win32;
using System.Diagnostics;
using System.Windows;

namespace Bloxstrap.UI.Elements.Dialogs
{
    /// <summary>Import, order and play the launcher's music.</summary>
    public partial class MusicWindow : WpfUiWindow
    {
        private bool _loading;

        public MusicWindow()
        {
            InitializeComponent();

            Loaded += (_, _) => Refresh();
            MusicPlayer.Changed += OnMusicChanged;
            Closed += (_, _) => MusicPlayer.Changed -= OnMusicChanged;
        }

        private void OnMusicChanged(object? sender, EventArgs e) => Dispatcher.Invoke(Refresh);

        private void Refresh()
        {
            _loading = true;

            EnableBox.IsChecked = App.Settings.Prop.MusicEnabled;
            ShuffleBox.IsChecked = App.Settings.Prop.MusicShuffle;
            VolumeSlider.Value = MusicPlayer.Volume;

            string? selected = (TrackList.SelectedItem as MusicTrack)?.Path;

            TrackList.ItemsSource = MusicPlayer.Playlist();
            TrackList.SelectedItem = selected is null
                ? MusicPlayer.Current
                : TrackList.Items.Cast<MusicTrack>().FirstOrDefault(x => x.Path == selected);

            _loading = false;

            PlayPauseButton.Content = MusicPlayer.IsPlaying ? "Pause" : "Play";

            // The decoder is a Windows feature, so the fix belongs here rather than
            // in a log file the player never sees.
            bool needsMedia = MusicPlayer.NeedsMediaPlayer;
            MediaWarning.Visibility = needsMedia ? Visibility.Visible : Visibility.Collapsed;
            MediaWarningText.Text = needsMedia
                ? WindowsMedia.ExplainMissing()
                : string.Empty;

            string? error = MusicPlayer.LastError;
            string? current = MusicPlayer.CurrentName;

            NowPlayingText.Text = error is not null
                ? "Problem: " + error
                : MusicPlayer.Playlist().Count == 0
                    ? "No tracks yet. Add MP3, WAV, M4A or FLAC files."
                    : current is null
                        ? "Ready to play."
                        : (MusicPlayer.IsPlaying ? "Playing: " : MusicPlayer.IsPaused ? "Paused: " : "Next: ") + current;
        }

        private void Enable_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.Prop.MusicEnabled = EnableBox.IsChecked == true;
            App.Settings.Save();

            if (App.Settings.Prop.MusicEnabled)
                MusicPlayer.Play(TimeSpan.FromSeconds(1));
            else
                MusicPlayer.FadeOutAndStop(TimeSpan.FromMilliseconds(700));

            Refresh();
        }

        private void Shuffle_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.Prop.MusicShuffle = ShuffleBox.IsChecked == true;
            App.Settings.Save();
        }

        private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading) return;

            MusicPlayer.Volume = (int)Math.Round(VolumeSlider.Value);
            App.Settings.Save();
        }

        private void PlayPause_Click(object sender, RoutedEventArgs e)
        {
            if (App.Settings.Prop.MusicEnabled != true && MusicPlayer.Playlist().Count > 0)
            {
                App.Settings.Prop.MusicEnabled = true;
                App.Settings.Save();
            }

            MusicPlayer.TogglePlayPause();
            Refresh();
        }

        private void Next_Click(object sender, RoutedEventArgs e)
        {
            MusicPlayer.Next();
            Refresh();
        }

        private void Previous_Click(object sender, RoutedEventArgs e)
        {
            MusicPlayer.Previous();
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

            int added = MusicPlayer.Import(dialog.FileNames);
            Refresh();

            NowPlayingText.Text = added == 0
                ? "Those files were not usable audio."
                : $"Added {added} track(s).";
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (TrackList.SelectedItem is not MusicTrack track)
            {
                NowPlayingText.Text = "Pick a track first.";
                return;
            }

            var confirm = Frontend.ShowMessageBox(
                $"Remove \"{track.Title}\" from the playlist and delete its copy in BuffStrap?",
                MessageBoxImage.Question, MessageBoxButton.YesNo);

            if (confirm != MessageBoxResult.Yes) return;

            MusicPlayer.Remove(track.Path);
            Refresh();
        }

        private void Up_Click(object sender, RoutedEventArgs e) => Shift(-1);

        private void Down_Click(object sender, RoutedEventArgs e) => Shift(1);

        private void Shift(int delta)
        {
            if (TrackList.SelectedItem is not MusicTrack track)
            {
                NowPlayingText.Text = "Pick a track first.";
                return;
            }

            MusicPlayer.Move(track.Path, delta);

            TrackList.ItemsSource = MusicPlayer.Playlist();
            TrackList.SelectedItem = TrackList.Items.Cast<MusicTrack>()
                .FirstOrDefault(x => x.Path == track.Path);
        }

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(MusicPlayer.Root);
                Process.Start("explorer.exe", MusicPlayer.Root);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("MusicWindow::Folder", ex.Message);
            }
        }

        private void InstallMedia_Click(object sender, RoutedEventArgs e)
        {
            InstallMediaButton.IsEnabled = false;

            if (!WindowsMedia.StartInstall(status => Dispatcher.Invoke(() => NowPlayingText.Text = status)))
            {
                InstallMediaButton.IsEnabled = true;
                NowPlayingText.Text = "The Windows install was cancelled or refused.";
            }
        }

        private void Done_Click(object sender, RoutedEventArgs e) => Close();
    }
}
