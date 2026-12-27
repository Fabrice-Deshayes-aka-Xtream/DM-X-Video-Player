using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using System;
using System.Runtime.InteropServices;

namespace DMXVideoPlayer.Controls
{
    public class VideoView : Control
    {
        private WriteableBitmap? _bitmap;
        private LibVLC? _libVLC;
        private MediaPlayer? _mediaPlayer;
        private readonly object _lock = new object();
        private uint _videoWidth;
        private uint _videoHeight;
        private double? _displayAspectRatio;

        public VideoView()
        {
            ClipToBounds = true;
        }

        public void Initialize(LibVLC libVLC)
        {
            _libVLC = libVLC;
            _mediaPlayer = new MediaPlayer(_libVLC);
            
            // Configure video callbacks BEFORE playing
            // This prevents VLC from opening an external window
            _mediaPlayer.SetVideoFormatCallbacks(SetupVideoFormat, null);
            _mediaPlayer.SetVideoCallbacks(Lock, null, Display);
        }

        /// <summary>
        /// Reads the display aspect ratio of a parsed media. Must be called before playing it.
        /// </summary>
        public void UpdateAspectRatio(LibVLCSharp.Shared.Media media)
        {
            double? aspectRatio = null;

            foreach (var track in media.Tracks)
            {
                if (track.TrackType != TrackType.Video) continue;

                var video = track.Data.Video;
                if (video.Width == 0 || video.Height == 0) continue;

                var sampleAspectRatio = video.SarNum > 0 && video.SarDen > 0
                    ? (double)video.SarNum / video.SarDen
                    : 1.0;
                var ratio = video.Width * sampleAspectRatio / video.Height;

                var isQuarterTurned = video.Orientation is VideoOrientation.LeftTop
                    or VideoOrientation.LeftBottom
                    or VideoOrientation.RightTop
                    or VideoOrientation.RightBottom;

                aspectRatio = isQuarterTurned ? 1 / ratio : ratio;
                break;
            }

            lock (_lock)
            {
                _displayAspectRatio = aspectRatio;
            }
        }

        private uint SetupVideoFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
        {
            Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);

            // LibVLC recommends pitches and lines to be multiples of 32
            var bufferWidth = AlignTo(width, 8);
            var bufferHeight = AlignTo(height, 32);
            pitches = bufferWidth * 4;
            lines = bufferHeight;

            lock (_lock)
            {
                _videoWidth = width;
                _videoHeight = height;

                _bitmap?.Dispose();
                _bitmap = new WriteableBitmap(
                    new PixelSize((int)bufferWidth, (int)bufferHeight),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Opaque);
            }

            return 1;
        }

        private static uint AlignTo(uint value, uint alignment) => (value + alignment - 1) / alignment * alignment;

        private IntPtr Lock(IntPtr opaque, IntPtr planes)
        {
            lock (_lock)
            {
                if (_bitmap != null)
                {
                    using var buffer = _bitmap.Lock();
                    Marshal.WriteIntPtr(planes, buffer.Address);
                }
            }
            return IntPtr.Zero;
        }

        private void Display(IntPtr opaque, IntPtr picture)
        {
            Dispatcher.UIThread.Post(() => InvalidateVisual());
        }

        public MediaPlayer? MediaPlayer => _mediaPlayer;

        public override void Render(DrawingContext context)
        {
            lock (_lock)
            {
                if (_bitmap != null)
                {
                    var sourceRect = new Rect(0, 0, _videoWidth, _videoHeight);

                    // Maintain aspect ratio
                    var aspectRatio = _displayAspectRatio ?? (double)_videoWidth / _videoHeight;
                    var scaledWidth = Math.Min(Bounds.Width, Bounds.Height * aspectRatio);
                    var scaledHeight = scaledWidth / aspectRatio;
                    var x = (Bounds.Width - scaledWidth) / 2;
                    var y = (Bounds.Height - scaledHeight) / 2;

                    var destRect = new Rect(x, y, scaledWidth, scaledHeight);

                    context.DrawImage(_bitmap, sourceRect, destRect);
                }
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            
            // Stop playback safely before disposing
            // Check for null only - if already disposed, Stop() will throw and we catch it
            try
            {
                if (_mediaPlayer != null)
                {
                    if (_mediaPlayer.IsPlaying)
                    {
                        _mediaPlayer.Stop();
                    }
                    _mediaPlayer.Dispose();
                    _mediaPlayer = null;
                }
            }
            catch (Exception)
            {
                // Ignore exceptions during detachment - native resources may already be released
            }
            
            lock (_lock)
            {
                _bitmap?.Dispose();
                _bitmap = null;
            }
        }
    }
}
