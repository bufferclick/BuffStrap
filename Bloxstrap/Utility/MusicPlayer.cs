using NAudio.Wave;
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
    /// The launcher's music, played with NAudio over the normal Windows wave
    /// output. Nothing here goes through Windows Media Player: MP3, WAV and AIFF
    /// are decoded by BuffStrap itself, so a PC without that feature still plays
    /// music, and there is no "version 10 or later is required" to install.
    ///
    /// One player belongs to the whole process, so opening settings, accounts or
    /// the music window never interrupts a track.
    /// </summary>
    public static class MusicPlayer
    {
        private static readonly string[] SupportedExtensions = { ".mp3", ".wav", ".aiff", ".aif", ".wma", ".m4a" };

        private static IWavePlayer? _output;
        private static AudioFileReader? _reader;
        private static DispatcherTimer? _fade;
        private static DispatcherTimer? _tick;
        private static int _index;
        private static bool _advanceOnStop;
        private static bool _advancing;
        private static bool _detachedWindowOpen;

        public static MusicState State { get; private set; } = MusicState.Stopped;
        public static bool DetachedWindowOpen => _detachedWindowOpen;
        public static bool ExitAfterDetachedWindowCloses { get; set; }

        public static void SetDetachedWindowOpen(bool isOpen) => _detachedWindowOpen = isOpen;

        public static string? LastError { get; private set; }

        public static bool IsPlaying => State == MusicState.Playing;
        public static bool IsPaused => State == MusicState.Paused;
        public static bool IsStarted => State != MusicState.Stopped;

        /// <summary>Raised when the track, the state or the volume changes.</summary>
        public static event EventHandler? Changed;

        /// <summary>Raised a few times a second while a track plays, for the seek bar.</summary>
        public static event EventHandler? Progress;

        public static string Root => Path.Combine(Paths.Base, "Music");

        public static bool IsSupported(string path) =>
            SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        // ------------------------------------------------------------- playlist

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

        public static int Volume
        {
            get => Math.Clamp(App.Settings.Prop.MusicVolume, 0, 100);
            set
            {
                App.Settings.Prop.MusicVolume = Math.Clamp(value, 0, 100);

                if (_reader is not null && _fade is null)
                    _reader.Volume = Volume / 100f;

                ThemeManager.SetThemeSongVolume(Volume);
            }
        }

        public static TimeSpan Position => _reader?.CurrentTime ?? TimeSpan.Zero;

        public static TimeSpan Duration => _reader?.TotalTime ?? TimeSpan.Zero;

        public static double ProgressFraction
        {
            get
            {
                if (_reader is null || _reader.TotalTime.TotalMilliseconds <= 0)
                    return 0;

                return Math.Clamp(_reader.CurrentTime.TotalMilliseconds / _reader.TotalTime.TotalMilliseconds, 0, 1);
            }
        }

        public static void Seek(double fraction)
        {
            if (_reader is null || !_reader.CanSeek)
                return;

            try
            {
                _reader.CurrentTime = TimeSpan.FromMilliseconds(_reader.TotalTime.TotalMilliseconds * Math.Clamp(fraction, 0, 1));
                RaiseProgress();
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("MusicPlayer::Seek", ex.Message);
            }
        }

        // ------------------------------------------------------------ playback

        public static void EnsureStart()
        {
            if (!App.Settings.Prop.MusicEnabled || ThemeManager.IsThemeSongPlaying || State != MusicState.Stopped || Playlist().Count == 0)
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

            // Play is an explicit user action (EnsureStart returns while a theme
            // soundtrack is active), so the playlist takes control immediately.
            ThemeManager.StopThemeSong();

            if (_index < 0 || _index >= playlist.Count)
                _index = 0;

            if (State == MusicState.Paused && _output is not null && _reader is not null)
            {
                _output.Play();
                State = MusicState.Playing;
                StartTicker();
                FadeTo(Volume / 100f, fadeIn == default ? TimeSpan.FromMilliseconds(250) : fadeIn);
                RaiseChanged();
                return;
            }

            Open(playlist[_index].Path, fadeIn == default ? TimeSpan.FromMilliseconds(400) : fadeIn);
        }

        public static void Pause()
        {
            if (State != MusicState.Playing)
                return;

            _output?.Pause();
            State = MusicState.Paused;
            _tick?.Stop();
            RaiseChanged();
        }

        public static void TogglePlayPause()
        {
            if (State == MusicState.Playing)
                Pause();
            else
                Play(TimeSpan.FromMilliseconds(300));
        }

        public static void Next()
        {
            var playlist = Playlist();
            if (playlist.Count == 0) return;

            _index = App.Settings.Prop.MusicShuffle && playlist.Count > 1
                ? Random.Shared.Next(playlist.Count)
                : (_index + 1) % playlist.Count;

            Open(playlist[_index].Path, TimeSpan.FromMilliseconds(250));
            RaiseChanged();
        }

        public static void Previous()
        {
            var playlist = Playlist();
            if (playlist.Count == 0) return;

            // Pressing back near the start of a track goes to the previous one.
            if (_reader is not null && _reader.CurrentTime > TimeSpan.FromSeconds(4))
            {
                Seek(0);
                return;
            }

            _index = (_index - 1 + playlist.Count) % playlist.Count;
            Open(playlist[_index].Path, TimeSpan.FromMilliseconds(250));
            RaiseChanged();
        }

        private static void Open(string path, TimeSpan fadeIn)
        {
            // An explicitly started playlist track supersedes the active theme song.
            ThemeManager.StopThemeSong();
            Close();

            try
            {
                _reader = new AudioFileReader(path) { Volume = fadeIn > TimeSpan.Zero ? 0f : Volume / 100f };
                _output = new WaveOutEvent { DesiredLatency = 220 };
                _output.Init(_reader);
                _output.PlaybackStopped += OnPlaybackStopped;
                _output.Play();

                _advanceOnStop = true;
                State = MusicState.Playing;
                LastError = null;

                StartTicker();
                FadeTo(Volume / 100f, fadeIn);

                App.Logger.WriteLine("MusicPlayer::Open", Path.GetFileName(path));
                RaiseChanged();
            }
            catch (Exception ex)
            {
                LastError = Explain(ex);
                App.Logger.WriteLine("MusicPlayer::Open", ex.ToString());
                Close();
                State = MusicState.Stopped;
                RaiseChanged();
            }
        }

        /// <summary>Turns a decoder or device failure into something worth reading.</summary>
        private static string Explain(Exception ex)
        {
            string extension = Current is null ? "" : Path.GetExtension(Current.Path).ToUpperInvariant();

            if (ex.Message.Contains("device", StringComparison.OrdinalIgnoreCase))
                return "No sound output was found. Check that a speaker or headset is connected.";

            if (extension is ".M4A" or ".WMA")
                return $"This PC cannot decode {extension.TrimStart('.')} files. Convert the track to MP3 and it will play.";

            return "That track could not be played: " + ex.Message;
        }

        private static void OnPlaybackStopped(object? sender, StoppedEventArgs e)
        {
            if (!_advanceOnStop || _advancing)
                return;

            if (e.Exception is not null)
            {
                LastError = Explain(e.Exception);
                App.Logger.WriteLine("MusicPlayer::PlaybackStopped", e.Exception.ToString());
                RaiseChanged();
                return;
            }

            // The track finished: the playlist carries on by itself.
            if (Playlist().Count > 1)
            {
                _advancing = true;

                try { Next(); }
                finally { _advancing = false; }
            }
            else
            {
                Stop();
            }
        }

        public static void FadeOutAndStop(TimeSpan duration)
        {
            if (State == MusicState.Stopped)
                return;

            FadeTo(0, duration, () => Stop());
        }

        public static void Stop()
        {
            _advanceOnStop = false;
            _fade?.Stop();
            _fade = null;
            _tick?.Stop();

            Close();

            State = MusicState.Stopped;
            _index = 0;
            RaiseChanged();
        }

        private static void Close()
        {
            try
            {
                if (_output is not null)
                {
                    _output.PlaybackStopped -= OnPlaybackStopped;
                    _output.Stop();
                    _output.Dispose();
                }
            }
            catch (Exception) { }

            try { _reader?.Dispose(); }
            catch (Exception) { }

            _output = null;
            _reader = null;
        }

        private static void FadeTo(float target, TimeSpan duration, Action? done = null)
        {
            _fade?.Stop();
            _fade = null;

            if (_reader is null)
            {
                done?.Invoke();
                return;
            }

            if (duration <= TimeSpan.Zero)
            {
                _reader.Volume = target;
                done?.Invoke();
                return;
            }

            float from = _reader.Volume;
            var started = DateTime.UtcNow;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };

            timer.Tick += (_, _) =>
            {
                if (_reader is null)
                {
                    timer.Stop();
                    return;
                }

                double progress = Math.Clamp(
                    (DateTime.UtcNow - started).TotalMilliseconds / duration.TotalMilliseconds, 0, 1);

                _reader.Volume = Math.Clamp(from + (float)((target - from) * progress), 0, 1);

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

        /// <summary>Keeps the seek bar moving while a track plays.</summary>
        private static void StartTicker()
        {
            // The handler is attached once, when the timer is created. Attaching
            // it on every start stacked another handler after each Stop/Play
            // cycle, so Progress fired more and more often.
            if (_tick is null)
            {
                _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                _tick.Tick += (_, _) => RaiseProgress();
            }

            if (!_tick.IsEnabled)
                _tick.Start();
        }

        private static void RaiseChanged()
        {
            try { Changed?.Invoke(null, EventArgs.Empty); }
            catch (Exception) { }
        }

        private static void RaiseProgress()
        {
            try { Progress?.Invoke(null, EventArgs.Empty); }
            catch (Exception) { }
        }

        // ------------------------------------------------------------- library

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
            try
            {
                var a = new FileInfo(first);
                var b = new FileInfo(second);

                if (a.Length != b.Length)
                    return false;

                return File.ReadAllBytes(first).SequenceEqual(File.ReadAllBytes(second));
            }
            catch (Exception)
            {
                return false;
            }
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
