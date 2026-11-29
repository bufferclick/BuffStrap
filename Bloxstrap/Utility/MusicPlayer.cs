using System.Windows.Media;
using System.Windows.Threading;

namespace Bloxstrap.Utility
{
    public enum MusicState
    {
        Stopped,
        Playing,
        Paused
    }

    /// <summary>One file in the launcher playlist.</summary>
    public sealed class MusicTrack
    {
        public string Path { get; init; } = "";
        public string Title { get; init; } = "";
        public override string ToString() => Title;
    }

    /// <summary>
    /// The launcher's music. It is one player for the whole process: the app
    /// starting starts it, opening settings or accounts never interrupts it, and
    /// it fades out only when Roblox is about to open or the app closes.
    ///
    /// Playback is driven by the media events rather than by hope: a track is
    /// opened, played once the media reports it is ready, and a file that cannot
    /// be decoded is logged, reported to the music window and skipped.
    /// </summary>
    public static class MusicPlayer
    {
        private static readonly string[] SupportedExtensions = { ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac" };

        private static MediaPlayer? _player;
        private static DispatcherTimer? _fade;
        private static int _index;
        private static bool _wantPlay;
        private static bool _fadingOut;

        public static MusicState State { get; private set; } = MusicState.Stopped;

        public static string? LastError { get; private set; }

        public static bool IsPlaying => State == MusicState.Playing;

        /// <summary>True when this PC cannot decode audio until a Windows feature is added.</summary>
        public static bool NeedsMediaPlayer => !WindowsMedia.IsAvailable();

        /// <summary>Installs the missing Windows media feature. Returns false if cancelled.</summary>
        public static bool InstallMediaPlayer() => WindowsMedia.StartInstall();
        public static bool IsPaused => State == MusicState.Paused;
        public static bool IsStarted => State != MusicState.Stopped;

        public static event EventHandler? Changed;

        public static string Root => Path.Combine(Paths.Base, "Music");

        public static bool IsSupported(string path) =>
            SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        // ------------------------------------------------------------- playlist

        /// <summary>Files in the music folder, in the order the settings remember.</summary>
        public static IReadOnlyList<MusicTrack> Playlist()
        {
            if (!Directory.Exists(Root))
                return Array.Empty<MusicTrack>();

            try
            {
                var saved = App.Settings.Prop.MusicTracks ?? new List<string>();

                var present = Directory.GetFiles(Root)
                    .Where(x => SupportedExtensions.Contains(Path.GetExtension(x).ToLowerInvariant()))
                    .ToList();

                var ordered = new List<string>();

                foreach (string name in saved)
                {
                    string? match = present.FirstOrDefault(x =>
                        Path.GetFileName(x).Equals(name, StringComparison.OrdinalIgnoreCase));

                    if (match is not null && !ordered.Contains(match, StringComparer.OrdinalIgnoreCase))
                        ordered.Add(match);
                }

                foreach (string file in present)
                {
                    if (!ordered.Contains(file, StringComparer.OrdinalIgnoreCase))
                        ordered.Add(file);
                }

                return ordered
                    .Select(x => new MusicTrack { Path = x, Title = Path.GetFileNameWithoutExtension(x) })
                    .ToList();
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("MusicPlayer::Playlist", ex.Message);
                return Array.Empty<MusicTrack>();
            }
        }

        public static MusicTrack? Current
        {
            get
            {
                var playlist = Playlist();
                return _index >= 0 && _index < playlist.Count ? playlist[_index] : null;
            }
        }

        public static string? CurrentName => Current?.Title;

        /// <summary>Volume from settings, as a 0-100 number the sliders use.</summary>
        public static int Volume
        {
            get => Math.Clamp(App.Settings.Prop.MusicVolume, 0, 100);
            set
            {
                App.Settings.Prop.MusicVolume = Math.Clamp(value, 0, 100);

                if (_player is not null && !_fadingOut)
                    _player.Volume = Volume / 100.0;
            }
        }

        // ------------------------------------------------------------ playback

        /// <summary>Starts the playlist if music is switched on and there is anything to play.</summary>
        public static void EnsureStart()
        {
            if (!App.Settings.Prop.MusicEnabled)
                return;

            if (State != MusicState.Stopped)
                return;

            if (Playlist().Count == 0)
                return;

            Play(TimeSpan.FromSeconds(2));
        }

        public static void Play(TimeSpan fadeIn = default)
        {
            var playlist = Playlist();

            if (playlist.Count == 0)
            {
                LastError = "There are no tracks in the music folder yet.";
                RaiseChanged();
                return;
            }

            if (_index < 0 || _index >= playlist.Count)
                _index = 0;

            if (State == MusicState.Paused && _player?.Source is not null)
            {
                _wantPlay = true;
                _player.Play();
                State = MusicState.Playing;
                FadeTo(Volume / 100.0, fadeIn == default ? TimeSpan.FromMilliseconds(300) : fadeIn);
                RaiseChanged();
                return;
            }

            Open(playlist[_index].Path, fadeIn);
        }

        public static void Pause()
        {
            if (State != MusicState.Playing)
                return;

            _wantPlay = false;
            _player?.Pause();
            State = MusicState.Paused;
            RaiseChanged();
        }

        public static void TogglePlayPause()
        {
            if (State == MusicState.Playing)
                Pause();
            else
                Play(TimeSpan.FromMilliseconds(400));
        }

        public static void Next()
        {
            var playlist = Playlist();
            if (playlist.Count == 0) return;

            _index = App.Settings.Prop.MusicShuffle && playlist.Count > 1
                ? Random.Shared.Next(playlist.Count)
                : (_index + 1) % playlist.Count;

            Open(playlist[_index].Path, TimeSpan.FromMilliseconds(300));
            RaiseChanged();
        }

        public static void Previous()
        {
            var playlist = Playlist();
            if (playlist.Count == 0) return;

            _index = (_index - 1 + playlist.Count) % playlist.Count;

            Open(playlist[_index].Path, TimeSpan.FromMilliseconds(300));
            RaiseChanged();
        }

        private static MediaPlayer Player
        {
            get
            {
                if (_player is not null)
                    return _player;

                var player = new MediaPlayer();
                player.MediaOpened += OnMediaOpened;
                player.MediaEnded += OnMediaEnded;
                player.MediaFailed += OnMediaFailed;
                player.Volume = Volume / 100.0;

                _player = player;
                return player;
            }
        }

        private static void Open(string path, TimeSpan fadeIn)
        {
            try
            {
                _wantPlay = true;
                _fadingOut = false;
                LastError = null;

                var player = Player;

                // Every track starts from silence and fades in, so switching never pops.
                player.Volume = fadeIn > TimeSpan.Zero ? 0 : Volume / 100.0;
                player.Open(new Uri(path, UriKind.Absolute));

                State = MusicState.Playing;
                App.Logger.WriteLine("MusicPlayer::Open", Path.GetFileName(path));

                FadeTo(Volume / 100.0, fadeIn);
                RaiseChanged();
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                App.Logger.WriteLine("MusicPlayer::Open", ex.ToString());
                RaiseChanged();
            }
        }

        private static void OnMediaOpened(object? sender, EventArgs e)
        {
            if (_player is null)
                return;

            if (!_player.HasAudio)
                LastError = "That file has no audio BuffStrap can play.";

            if (!_fadingOut)
                _player.Volume = Volume / 100.0;

            if (_wantPlay)
                _player.Play();

            RaiseChanged();
        }

        private static void OnMediaEnded(object? sender, EventArgs e) => Next();

        private static void OnMediaFailed(object? sender, ExceptionEventArgs e)
        {
            LastError = e.ErrorException?.Message ?? "That track could not be played.";
            App.Logger.WriteLine("MusicPlayer::MediaFailed", e.ErrorException?.ToString() ?? LastError);

            // The one failure worth naming: the decoder itself is missing.
            if (LastError.Contains("Media Player", StringComparison.OrdinalIgnoreCase))
            {
                WindowsMedia.MarkMissing();
                LastError = WindowsMedia.ExplainMissing();
            }

            // One broken file should not silence the playlist.
            if (_wantPlay && Playlist().Count > 1)
                Next();
            else
                RaiseChanged();
        }

        /// <summary>Fades out, then stops. Used when Roblox is about to open.</summary>
        public static void FadeOutAndStop(TimeSpan duration)
        {
            if (State == MusicState.Stopped)
                return;

            _fadingOut = true;

            FadeTo(0, duration, () =>
            {
                _wantPlay = false;
                _fadingOut = false;

                try
                {
                    _player?.Stop();
                    _player?.Close();
                }
                catch (Exception) { }

                State = MusicState.Stopped;
                _index = 0;
                RaiseChanged();
            });
        }

        /// <summary>Stops immediately.</summary>
        public static void Stop()
        {
            _fade?.Stop();
            _fade = null;
            _fadingOut = false;
            _wantPlay = false;
            try
            {
                _player?.Stop();
                _player?.Close();
            }
            catch (Exception) { }

            State = MusicState.Stopped;
            _index = 0;
            RaiseChanged();
        }

        private static void FadeTo(double target, TimeSpan duration, Action? done = null)
        {
            _fade?.Stop();
            _fade = null;

            if (_player is null)
            {
                done?.Invoke();
                return;
            }

            if (duration <= TimeSpan.Zero)
            {
                _player.Volume = target;
                done?.Invoke();
                return;
            }

            double from = _player.Volume;
            var started = DateTime.UtcNow;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            timer.Tick += (_, _) =>
            {
                if (_player is null)
                {
                    timer.Stop();
                    return;
                }

                double progress = Math.Clamp(
                    (DateTime.UtcNow - started).TotalMilliseconds / duration.TotalMilliseconds, 0, 1);

                _player.Volume = from + (target - from) * progress;

                if (progress < 1)
                    return;

                timer.Stop();

                if (ReferenceEquals(_fade, timer))
                    _fade = null;

                done?.Invoke();
            };

            _fade = timer;
            timer.Start();
        }

        private static void RaiseChanged()
        {
            try { Changed?.Invoke(null, EventArgs.Empty); }
            catch (Exception) { }
        }

        // ------------------------------------------------------------ library

        /// <summary>Copies files into the music folder and returns how many were added.</summary>
        public static int Import(IEnumerable<string> files)
        {
            Directory.CreateDirectory(Root);

            var saved = App.Settings.Prop.MusicTracks ??= new List<string>();
            int added = 0;

            foreach (string file in files)
            {
                if (!File.Exists(file) || !IsSupported(file))
                    continue;

                try
                {
                    string name = Path.GetFileName(file);
                    string target = Path.Combine(Root, name);

                    int copy = 2;
                    while (File.Exists(target) && !SameFile(target, file))
                        target = Path.Combine(Root, $"{Path.GetFileNameWithoutExtension(file)} ({copy++}){Path.GetExtension(file)}");

                    if (!File.Exists(target))
                        File.Copy(file, target);

                    if (!saved.Contains(Path.GetFileName(target), StringComparer.OrdinalIgnoreCase))
                        saved.Add(Path.GetFileName(target));

                    added++;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine("MusicPlayer::Import", ex.Message);
                }
            }

            App.Settings.Save();
            RaiseChanged();
            return added;
        }

        private static bool SameFile(string first, string second)
        {
            var a = new FileInfo(first);
            var b = new FileInfo(second);

            if (a.Length != b.Length)
                return false;

            return File.ReadAllBytes(first).SequenceEqual(File.ReadAllBytes(second));
        }

        public static void Remove(string path)
        {
            string name = Path.GetFileName(path);

            var saved = App.Settings.Prop.MusicTracks ??= new List<string>();
            saved.RemoveAll(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));

            bool wasCurrent = Current?.Path.Equals(path, StringComparison.OrdinalIgnoreCase) == true;

            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("MusicPlayer::Remove", ex.Message);
            }

            if (Playlist().Count == 0)
                Stop();
            else if (wasCurrent)
                Next();

            App.Settings.Save();
            RaiseChanged();
        }

        /// <summary>Moves a track up or down the playlist and remembers the order.</summary>
        public static void Move(string path, int delta)
        {
            var order = Playlist().Select(x => Path.GetFileName(x.Path)).ToList();

            int index = order.FindIndex(x => x.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
            int target = index + delta;

            if (index < 0 || target < 0 || target >= order.Count)
                return;

            (order[index], order[target]) = (order[target], order[index]);

            App.Settings.Prop.MusicTracks = order;
            App.Settings.Save();
            RaiseChanged();
        }
    }
}
