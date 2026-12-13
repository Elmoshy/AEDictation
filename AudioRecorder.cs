using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AEDictation
{
    public sealed class MicDevice
    {
        public int Index { get; set; }
        public string Name { get; set; } = "";
    }

    /// <summary>
    /// Records 16 kHz mono 16-bit PCM using the Windows waveIn API.
    /// No third-party libraries.
    /// </summary>
    public sealed class AudioRecorder : IDisposable
    {
        public const int SampleRate = 16000;

        private IntPtr _hWaveIn = IntPtr.Zero;
        private readonly List<IntPtr> _headers = new List<IntPtr>();
        private readonly List<IntPtr> _buffers = new List<IntPtr>();
        private readonly object _lock = new object();
        private readonly List<byte> _pcm = new List<byte>();
        private volatile bool _active;
        private volatile bool _closing;
        private int _inCallback;
        private readonly WaveInProc _callback;

        // auto-stop: after real speech, a configurable pause ends the recording
        // so the user doesn't have to press the hotkey again (and we send less
        // audio). 0 disables auto-stop.
        public event Action SilenceTimeout;
        private DateTime _lastLoudUtc;
        private bool _speechSeen;
        private bool _autoStopFired;

        /// <summary>Milliseconds of quiet after speech that stop the recording. 0 = never.</summary>
        public int SilenceMs { get; set; } = 1200;

        /// <summary>waveIn device index, or -1 for the Windows default device.</summary>
        public int DeviceId { get; set; } = -1;

        private static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(180);
        private DateTime _startedUtc;
        private const int SpeechPeakThreshold = 1200;   // ~4% of full scale

        private const int Buffers = 3;
        private const int BufferMs = 200;
        private static readonly int BufferBytes =
            SampleRate * 2 * BufferMs / 1000;

        public AudioRecorder()
        {
            _callback = Callback;
        }

        public bool IsRecording => _active;

        public event Action<float> Level;

        public void Start()
        {
            lock (_lock)
            {
                if (_active) return;
                _pcm.Clear();

                var fmt = new WaveFormatEx
                {
                    wFormatTag = 1,
                    nChannels = 1,
                    nSamplesPerSec = SampleRate,
                    nAvgBytesPerSec = SampleRate * 2,
                    nBlockAlign = 2,
                    wBitsPerSample = 16,
                    cbSize = 0
                };

                int r = waveInOpen(out _hWaveIn, DeviceId < 0 ? 0xFFFFFFFFu : (uint)DeviceId,
                    ref fmt, _callback, IntPtr.Zero, 0x00030000);
                if (r != 0 && DeviceId >= 0)
                {
                    // the selected microphone disappeared (USB unplugged, ...)
                    Log.Write("mic device " + DeviceId + " open failed: " + r + ", using the default device");
                    r = waveInOpen(out _hWaveIn, 0xFFFFFFFFu, ref fmt, _callback, IntPtr.Zero, 0x00030000);
                }
                if (r != 0)
                    throw new InvalidOperationException("waveInOpen failed: " + r);

                for (int i = 0; i < Buffers; i++)
                    AddBuffer();

                _closing = false;
                r = waveInStart(_hWaveIn);
                if (r != 0)
                {
                    Close();
                    throw new InvalidOperationException("waveInStart failed: " + r);
                }
                _speechSeen = false;
                _autoStopFired = false;
                _startedUtc = _lastLoudUtc = DateTime.UtcNow;
                _active = true;
            }
        }

        public byte[] Stop()
        {
            bool wasActive;
            lock (_lock)
            {
                wasActive = _active;
                _active = false;
                _closing = true;
            }
            if (!wasActive) return new byte[0];

            waveInStop(_hWaveIn);
            waveInReset(_hWaveIn);

            // The driver can still be inside Callback right now. Freeing the
            // headers/buffers before it returns crashed the app (access
            // violation), so wait for the in-flight callback to finish first.
            // No lock is held here: the callback takes it for a moment.
            DateTime deadline = DateTime.UtcNow.AddSeconds(2);
            while (System.Threading.Volatile.Read(ref _inCallback) > 0 && DateTime.UtcNow < deadline)
                System.Threading.Thread.Sleep(5);

            byte[] data;
            lock (_lock) data = _pcm.ToArray();
            Close();
            return data;
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>Recording devices reported by winmm, in system order.</summary>
        public static List<MicDevice> GetDevices()
        {
            var list = new List<MicDevice>();
            try
            {
                int count = waveInGetNumDevs();
                for (int i = 0; i < count; i++)
                {
                    WaveInCaps caps;
                    int r = waveInGetDevCaps((UIntPtr)i, out caps, Marshal.SizeOf(typeof(WaveInCaps)));
                    string name = r == 0 && !string.IsNullOrWhiteSpace(caps.szPname)
                        ? caps.szPname.Trim()
                        : "Microphone " + (i + 1);
                    list.Add(new MicDevice { Index = i, Name = name });
                }
            }
            catch (Exception e) { Log.Write("mic enumeration failed: " + e.Message); }
            return list;
        }

        private void AddBuffer()
        {
            IntPtr buf = Marshal.AllocHGlobal(BufferBytes);
            IntPtr hdr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WaveHeader)));

            var wh = new WaveHeader
            {
                lpData = buf,
                dwBufferLength = BufferBytes,
                dwBytesRecorded = 0,
                dwUser = IntPtr.Zero,
                dwFlags = 0,
                dwLoops = 0,
                lpNext = IntPtr.Zero,
                reserved = IntPtr.Zero
            };
            Marshal.StructureToPtr(wh, hdr, false);

            _buffers.Add(buf);
            _headers.Add(hdr);

            waveInPrepareHeader(_hWaveIn, hdr, Marshal.SizeOf(typeof(WaveHeader)));
            waveInAddBuffer(_hWaveIn, hdr, Marshal.SizeOf(typeof(WaveHeader)));
        }

        private void Callback(IntPtr hIn, int uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
        {
            const int WIM_DATA = 0x3C0;
            if (uMsg != WIM_DATA || !_active) return;

            System.Threading.Interlocked.Increment(ref _inCallback);
            IntPtr hdrPtr = dwParam1;
            try
            {
                var wh = (WaveHeader)Marshal.PtrToStructure(hdrPtr, typeof(WaveHeader));
                if (wh.dwBytesRecorded > 0)
                {
                    byte[] chunk = new byte[wh.dwBytesRecorded];
                    Marshal.Copy(wh.lpData, chunk, 0, chunk.Length);
                    lock (_lock)
                    {
                        _pcm.AddRange(chunk);
                    }
                    // compute peak for the level event
                    int peak = 0;
                    for (int i = 0; i + 1 < chunk.Length; i += 2)
                    {
                        int v = AudioService.Peak(BitConverter.ToInt16(chunk, i));
                        if (v > peak) peak = v;
                    }
                    float level = Math.Min(1f, peak / 32768f * 2.4f);
                    Level?.Invoke(level);

                    var now = DateTime.UtcNow;
                    int silenceMs = SilenceMs;
                    if (peak > SpeechPeakThreshold)
                    {
                        _speechSeen = true;
                        _lastLoudUtc = now;
                    }
                    else if (!_autoStopFired && _speechSeen && silenceMs > 0 && _pcm.Count > SampleRate
                             && (now - _lastLoudUtc).TotalMilliseconds >= silenceMs)
                    {
                        // fired outside the lock above, so Stop() can take it now
                        _autoStopFired = true;
                        SilenceTimeout?.Invoke();
                    }
                    else if (!_autoStopFired && (now - _startedUtc) >= MaxDuration)
                    {
                        _autoStopFired = true;
                        SilenceTimeout?.Invoke();
                    }
                }
            }
            catch { }
            finally
            {
                // always recycle the buffer, even when the code above failed:
                // otherwise the driver runs out of its 3 buffers and recording
                // keeps showing "recording" while no audio is captured
                if (_active && !_closing)
                {
                    try { waveInAddBuffer(hIn, hdrPtr, Marshal.SizeOf(typeof(WaveHeader))); }
                    catch { }
                }
                // last: Stop() waits for this to reach zero before freeing memory
                System.Threading.Interlocked.Decrement(ref _inCallback);
            }
        }

        private void Close()
        {
            if (_hWaveIn != IntPtr.Zero)
            {
                waveInStop(_hWaveIn);
                for (int i = 0; i < _headers.Count; i++)
                {
                    waveInUnprepareHeader(_hWaveIn, _headers[i], Marshal.SizeOf(typeof(WaveHeader)));
                }
                waveInClose(_hWaveIn);
                _hWaveIn = IntPtr.Zero;
            }
            foreach (IntPtr p in _headers) Marshal.FreeHGlobal(p);
            foreach (IntPtr p in _buffers) Marshal.FreeHGlobal(p);
            _headers.Clear();
            _buffers.Clear();
        }

        // ---- P/Invoke declarations ----
        private delegate void WaveInProc(IntPtr hIn, int uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormatEx
        {
            public short wFormatTag;
            public short nChannels;
            public int nSamplesPerSec;
            public int nAvgBytesPerSec;
            public short nBlockAlign;
            public short wBitsPerSample;
            public short cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            public IntPtr lpData;
            public int dwBufferLength;
            public int dwBytesRecorded;
            public IntPtr dwUser;
            public int dwFlags;
            public int dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WaveInCaps
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
        }

        [DllImport("winmm.dll", ExactSpelling = true)]
        private static extern int waveInGetNumDevs();

        // waveInGetDevCapsW is the only exported spelling (there is no plain
        // "waveInGetDevCaps" entry point), so name it explicitly
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "waveInGetDevCapsW")]
        private static extern int waveInGetDevCaps(UIntPtr uDeviceID, out WaveInCaps lpCaps, int cbCaps);

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr hWaveIn, uint uDeviceID, ref WaveFormatEx lpFormat, WaveInProc dwCallback, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hIn, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hIn, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hIn, IntPtr pwh, int cbwh);

        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hIn);

        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hIn);

        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hIn);

        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hIn);
    }
}
