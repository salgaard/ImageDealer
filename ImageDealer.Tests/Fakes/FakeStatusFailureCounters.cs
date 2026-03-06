using ImageDealer.Services.BackgroundServices;

namespace ImageDealer.Tests.Fakes;

internal sealed class FakeStatusFailureCounters : IStatusFailureCounters
{
    public int CompressionRetryFailures { get; }
    public int UploadStagingRetryFailures { get; }
    public int UploadRetryFailures { get; }
    public int ProductUpdateFailures { get; }

    public FakeStatusFailureCounters(int compression, int uploadStaging, int uploadRetry, int productUpdate)
    {
        CompressionRetryFailures = compression;
        UploadStagingRetryFailures = uploadStaging;
        UploadRetryFailures = uploadRetry;
        ProductUpdateFailures = productUpdate;
    }
}
