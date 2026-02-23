using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace ImageDealer.Services
{
    public sealed class HybridImageBuffer : IDisposable
    {
        private readonly Bitmap _bitmap;
        private readonly BitmapData _bmpData;
        public NetVips.Image VipsImage { get; }

        public HybridImageBuffer(Bitmap bitmap, BitmapData bmpData, NetVips.Image vipsImage)
        {
            _bitmap = bitmap;
            _bmpData = bmpData;
            VipsImage = vipsImage;
        }

        public void Dispose()
        {
            VipsImage?.Dispose();
            if (_bmpData != null) _bitmap.UnlockBits(_bmpData);
            _bitmap?.Dispose();
        }
    }
}
