using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Services
{
    public interface IImageCompressionService
    {
        Task<bool> CompressToJpegAsync(
            string sourcePath,
            string destinationPath,
            int quality,
            double[]? transparencyBackground,
            CancellationToken cancellationToken);

        Task<bool> CompressToJpegXLLossyAsync(
            string sourcePath,
            string destinationPath,
            double distance,
            int effort,
            bool modular,
            CancellationToken cancellationToken);

        Task<bool> CompressToJpegXLLosslessAsync(
            string sourcePath,
            string destinationPath,
            int effort,
            CancellationToken cancellationToken);
    }
}
