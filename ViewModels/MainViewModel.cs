using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LAFConfigurator.Services.Infrastructure;

namespace LAFConfigurator.ViewModels
{
    public class MainViewModel : BaseViewModel
    {
        /// <summary>One phase row in the Process Log (text + colour, both notify).</summary>
        public class PhaseLine : BaseViewModel
        {
            private string _text;
            public string Text { get => _text; set => SetField(ref _text, value); }

            private Brush _color;
            public Brush Color { get => _color; set => SetField(ref _color, value); }

            // Bold while this phase is the CURRENT (running) one, Normal once completed, so the
            // current phase stands out in the Process Log.
            private FontWeight _fontWeight = FontWeights.Normal;
            public FontWeight FontWeight { get => _fontWeight; set => SetField(ref _fontWeight, value); }

            /// <summary>The bare phase label, e.g. "PHASE 1/5 - READ EXCEL & BUILD PLAN".</summary>
            public string Label { get; set; }
        }

        private string _userName;
        private string _currentDate;
        private string _currentTime;
        private string _status = "WAITING FOR RESPONSE";
        private int _progress;

        private readonly DispatcherTimer _timer;
        private PhaseLine _currentPhase;
        private bool _usesLogBanners;

        /// <summary>Phase-level progress shown in the Process Log panel - NOT the full log.</summary>
        public ObservableCollection<PhaseLine> ProcessLog { get; } = new ObservableCollection<PhaseLine>();

        public string UserName { get => _userName; set => SetField(ref _userName, value); }
        public string CurrentDate { get => _currentDate; set => SetField(ref _currentDate, value); }
        public string CurrentTime { get => _currentTime; set => SetField(ref _currentTime, value); }

        /// <summary>The line under the log box (was the static "WAITING FOR RESPONSE").</summary>
        public string Status { get => _status; set => SetField(ref _status, value); }

        /// <summary>0-100 for an optional progress bar.</summary>
        public int Progress { get => _progress; set => SetField(ref _progress, value); }

        public MainViewModel()
        {
            UserName = Environment.UserName;

            UpdateDateTime();

            _timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };

            _timer.Tick += (s, e) => UpdateDateTime();
            _timer.Start();

            // Show ONLY the phase steps ("Phase 1 completed", "Phase 2 running", ...) in the
            // Process Log - the full detail stays in the log file. Phase banners come through
            // the logger as "===== PHASE n/5 - ... ====="; everything else is ignored here.
            LoggerService.LogAdded += OnLog;
            ProgressService.ProgressChanged += OnProgress;
        }

        private void OnLog(LogLevel level, string module, string message)
        {
            if (string.IsNullOrEmpty(message) ||
                message.IndexOf("PHASE ", StringComparison.OrdinalIgnoreCase) < 0)
                return;

            // Turn "===== PHASE 1/5  -  READ EXCEL & BUILD PLAN  (business logic) ====="
            // into the clean label "PHASE 1/5  -  READ EXCEL & BUILD PLAN  (business logic)".
            string label = message.Replace("=", string.Empty).Trim();

            RunOnUi(() =>
            {
                _usesLogBanners = true;
                // The previous phase is done the moment a new one starts.
                MarkCurrentPhaseCompleted();

                var line = new PhaseLine
                {
                    Label = label,
                    Text = "> " + label + "  -  running...",
                    Color = Brushes.DarkOrange,
                    FontWeight = FontWeights.Bold
                };

                ProcessLog.Add(line);
                _currentPhase = line;
            });
        }

        private void OnProgress(int percent, string message)
        {
            RunOnUi(() =>
            {
                if (percent == 0)
                {
                    // A new run is starting - clear the previous phase list.
                    ProcessLog.Clear();
                    _currentPhase = null;
                    _usesLogBanners = false;
                }

                if (percent >= 0)
                    Progress = Math.Max(0, Math.Min(100, percent));

                if (!string.IsNullOrWhiteSpace(message))
                    Status = message;

                // LAF demo reports its phases through ProgressService, not logger banners.
                if (!_usesLogBanners && percent > 0 && percent < 100 &&
                    !string.IsNullOrWhiteSpace(message) &&
                    (_currentPhase == null || _currentPhase.Label != message))
                {
                    MarkCurrentPhaseCompleted();
                    var line = new PhaseLine
                    {
                        Label = message,
                        Text = "> " + message + "  -  running...",
                        Color = Brushes.DarkOrange,
                        FontWeight = FontWeights.Bold
                    };
                    ProcessLog.Add(line);
                    _currentPhase = line;
                }

                if (percent >= 100 && _currentPhase != null)
                {
                    bool failed = !string.IsNullOrEmpty(message) &&
                        (message.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         message.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         message.IndexOf("terminat", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (failed)
                    {
                        _currentPhase.Text = _currentPhase.Label + "  -  " + message;
                        _currentPhase.Color = Brushes.Firebrick;
                        _currentPhase.FontWeight = FontWeights.Normal;
                    }
                    else
                        MarkCurrentPhaseCompleted();
                }
            });
        }

        private void MarkCurrentPhaseCompleted()
        {
            if (_currentPhase == null)
                return;

            _currentPhase.Text = "OK  " + _currentPhase.Label + "  -  completed";
            _currentPhase.Color = Brushes.Green;
            _currentPhase.FontWeight = FontWeights.Normal;
        }

        private static void RunOnUi(Action action)
        {
            Dispatcher disp = Application.Current?.Dispatcher;
            if (disp == null)
                action();
            else
                disp.BeginInvoke(action);
        }

        private void UpdateDateTime()
        {
            CurrentDate = DateTime.Now.ToString("dd-MMM-yyyy");
            CurrentTime = DateTime.Now.ToString("HH:mm:ss");
        }
    }
}
