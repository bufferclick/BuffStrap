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
        private bool _draggingSeek;
        private int _unmutedVolume = -1;

        public MusicWindow()
        {
            InitializeComponent();

            Loaded += (_, _) => Refresh();
            MusicPlayer.Changed += OnMusicChanged;
            MusicPlayer.Progress += OnMusicProgress;
            Closed += (_, _) =>
            {
                MusicPlayer.Changed -= OnMusicChanged;
                MusicPlayer.Progress -= OnMusicProgress;
            };
        }

        private void OnMusicChanged(object? sender, EventArgs e) => Dispatcher.Invoke(Refresh);

        private void OnMusicProgress(object? sender, EventArgs e) => Dispatcher.Invoke(UpdateProgress);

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

            string? error = MusicPlayer.LastError;
            string? current = MusicPlayer.CurrentName;

            NowPlayingText.Text = error
                ?? (MusicPlayer.Playlist().Count == 0
                    ? "No tracks yet. Add MP3, WAV or AIFF files."
                    : current is null
                        ? "Ready to play."
                        : (MusicPlayer.IsPlaying ? "Playing: " : MusicPlayer.IsPaused ? "Paused: " : "Next: ") + current);

            UpdateProgress();
        }

        private void UpdateProgress()
        {
            if (_draggingSeek)
                return;

            _loading = true;
            SeekSlider.Value = MusicPlayer.ProgressFraction;
            _loading = false;

            PositionText.Text = Clock(MusicPlayer.Position);
            DurationText.Text = Clock(MusicPlayer.Duration);
        }

        private static string Clock(TimeSpan time) =>
            time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

        private void Enable_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.Prop.MusicEnabled = EnableBox.IsChecked == true;
            App.Settings.Save();

            if (App.Settings.Prop.MusicEnabled)
                MusicPlayer.Play(TimeSpan.FromSeconds(1));
            else
                MusicPlayer.FadeOutAndStop(TimeSpan.FromMilliseconds(600));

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

        private void Mute_Click(object sender, RoutedEventArgs e)
        {
            if (MusicPlayer.Volume > 0)
            {
                _unmutedVolume = MusicPlayer.Volume;
                MusicPlayer.Volume = 0;
            }
            else
            {
                MusicPlayer.Volume = _unmutedVolume > 0 ? _unmutedVolume : 35;
            }

            App.Settings.Save();
            Refresh();
        }

        private void Seek_DragStarted(object sender, RoutedEventArgs e) => _draggingSeek = true;

        private void Seek_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // The slider reports its initial value while the XAML is still loading.
            if (_loading || PositionText is null) return;

            // Slider.ValueChanged fires while dragging as well, so seeking follows
            // the thumb instead of waiting for the release.
            MusicPlayer.Seek(e.NewValue);
            _draggingSeek = false;

            PositionText.Text = Clock(MusicPlayer.Position);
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
                Filter = "Audio files (*.mp3;*.wav;*.aiff;*.aif;*.m4a;*.wma)|*.mp3;*.wav;*.aiff;*.aif;*.m4a;*.wma|All files (*.*)|*.*"
            };

            if (dialog.ShowDialog() != true) return;

            int added = MusicPlayer.Import(dialog.FileNames);
            Refresh();

            NowPlayingText.Text = added == 0
                ? "Those files are not audio BuffStrap can play."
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

        private void Done_Click(object sender, RoutedEventArgs e) => Close();
    }
}
