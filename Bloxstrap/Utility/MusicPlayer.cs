using System.Windows.Media;
using System.Windows.Threading;

namespace Bloxstrap.Utility
{
    /// <summary>
    /// Background music for the launcher. It lives for the whole process, so a
    /// settings window (or the accounts manager) never interrupts it, and it is
    /// tied to no window at all: the app starting starts the music, the app going
    /// away stops it.
    /// </summary>
    public static class MusicPlayer
    {
        private static readonly string[] SupportedExtensions = { ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac" };

        private static readonly MediaPlayer Player = new();
        private static DispatcherTimer? _tick;
        private static int _index = -1;
        private static double _targetVolume;
        private static bool _fadingOut;
        private static bool _started;

        public static string Root => Path.Combine(Paths.Base, "Music");

        public static bool IsSupported(string path) =>
            SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        /// <summary>Imported tracks, in playlist order.</summary>
        public static IReadOnlyList<string> Tracks()
        {
            if (!Directory.Exists(Root)) return Array.Empty<string>();

            try
            {
                var saved = App.Settings.Prop.MusicTracks ?? new List<string>();
                var existing = Directory.GetFiles(Root)
                    .Where(x => SupportedExtensions.Contains(Path.GetExtension(x).ToLowerInvariant()))
                    .ToList();

                var ordered = saved
                    .Select(name => existing.FirstOrDefault(x => Path.GetFileName(x).Equals(name, StringComparison.OrdinalIgnoreCase)))
                    .Where(x => x is not null)
                    .Select(x => x!)
                    .ToList();

                foreach (string file in existing)
                {
                    if (!ordered.Contains(file, StringComparer.OrdinalIgnoreCase))
                        ordered.Add(file);
                }

                return ordered;
            }
            catch (Exception) { return Array.Empty<string>(); }
        }

        public static string? CurrentName => _index >= 0 && _index < Tracks().Count
            ? Path.GetFileNameWithoutExtension(Tracks()[_index])
            : null;

        public static bool IsPlaying => _started && Player.Source is not null;

        public static event EventHandler? Changed;

        private static void RaiseChanged()
        {
            try { Changed?.Invoke(null, EventArgs.Empty); } catch (Exception) { }
        }

        /// <summary>Volume from settings, as a 0-100 number.</summary>
        public static int Volume
        {
            get => Math.Clamp(App.Settings.Prop.MusicVolume, 0, 100);
            set
            {
                App.Settings.Prop.MusicVolume = Math.Clamp(value, 0, 100);
                _targetVolume = Volume / 100.0;
                if (!_fadingOut)
                    Player.Volume = _targetVolume;
            }
        }

        /// <summary>Starts looping playback with a fade in, if music is enabled.</summary>
        public static void StartIfEnabled()
        {
            if (!App.Settings.Prop.MusicEnabled) return;
            if (Tracks().Count == 0) return;

            Start(TimeSpan.FromSeconds(2));
        }

        public static void Start(TimeSpan fadeIn)
        {
            var tracks = Tracks();
            if (tracks.Count == 0) return;

            if (_index < 0) _index = 0;

            _started = true;
            _fadingOut = false;
            Player.Volume = 0;

            PlayCurrent();

            FadeTo(_targetVolume = Volume / 100.0, fadeIn);
            RaiseChanged();
        }

        private static void PlayCurrent()
        {
            var tracks = Tracks();
            if (tracks.Count == 0) { Stop(); return; }

            if (_index < 0 || _index >= tracks.Count) _index = 0;

            try
            {
                Player.Open(new Uri(tracks[_index]));
                Player.Play();
                Player.MediaEnded -= OnMediaEnded;
                Player.MediaEnded += OnMediaEnded;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("MusicPlayer::PlayCurrent", ex.Message);
            }
        }

        private static void OnMediaEnded(object? sender, EventArgs e)
        {
            var tracks = Tracks();
            if (tracks.Count == 0) return;

            _index = App.Settings.Prop.MusicShuffle && tracks.Count > 1
                ? Random.Shared.Next(tracks.Count)
                : (_index + 1) % tracks.Count;

            PlayCurrent();
            Player.Volume = _targetVolume;
            RaiseChanged();
        }

        public static void Next()
        {
            var tracks = Tracks();
            if (tracks.Count == 0) return;
            _index = (_index + 1) % tracks.Count;
            PlayCurrent();
            RaiseChanged();
        }

        public static void TogglePause()
        {
            if (!_started || Player.Source is null)
            {
                Start(TimeSpan.FromSeconds(0.6));
                return;
            }

            if (IsPaused)
            {
                Player.Play();
                IsPaused = false;
            }
            else
            {
                Player.Pause();
                IsPaused = true;
            }

            RaiseChanged();
        }

        public static bool IsPaused { get; private set; }

        /// <summary>Fades out and stops, used when Roblox is about to open.</summary>
        public static void FadeOutAndStop(TimeSpan duration)
        {
            if (!_started) return;
            _fadingOut = true;
            FadeTo(0, duration, () =>
            {
                Player.Stop();
                Player.Close();
                _started = false;
                IsPaused = false;
                _index = -1;
                RaiseChanged();
            });
        }

        public static void Stop()
        {
            try
            {
                Player.Stop();
                Player.Close();
            }
            catch (Exception) { }

            _started = false;
            IsPaused = false;
            _index = -1;
            RaiseChanged();
        }

        private static void FadeTo(double target, TimeSpan duration, Action? done = null)
        {
            _tick?.Stop();

            if (duration <= TimeSpan.Zero)
            {
                Player.Volume = target;
                done?.Invoke();
                return;
            }

            double from = Player.Volume;
            var started = DateTime.UtcNow;

            _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _tick.Tick += (_, _) =>
            {
                double progress = Math.Clamp((DateTime.UtcNow - started).TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
                Player.Volume = from + (target - from) * progress;

                if (progress < 1) return;

                _tick!.Stop();
                _tick = null;
                done?.Invoke();
            };
            _tick.Start();
        }

        /// <summary>Adds files to the playlist and returns how many were imported.</summary>
        public static int Import(IEnumerable<string> files)
        {
            Directory.CreateDirectory(Root);
            var saved = App.Settings.Prop.MusicTracks ??= new List<string>();
            int added = 0;

            foreach (string file in files)
            {
                if (!File.Exists(file) || !IsSupported(file)) continue;

                try
                {
                    string name = Path.GetFileName(file);
                    string target = Path.Combine(Root, name);
                    int copy = 2;
                    while (File.Exists(target) && !File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(file)))
                    {
                        target = Path.Combine(Root, Path.GetFileNameWithoutExtension(file) + $" ({copy++})" + Path.GetExtension(file));
                    }

                    if (!File.Exists(target)) File.Copy(file, target);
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

        public static void Remove(string path)
        {
            string name = Path.GetFileName(path);
            var saved = App.Settings.Prop.MusicTracks ??= new List<string>();
            saved.RemoveAll(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));

            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }

            if (Tracks().Count == 0) Stop();

            App.Settings.Save();
            RaiseChanged();
        }
    }
}
