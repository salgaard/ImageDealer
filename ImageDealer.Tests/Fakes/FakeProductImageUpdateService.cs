using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ImageDealer.Services;
using Shared.Results;
using Shared.Serialization;

namespace ImageDealer.Tests.Fakes;

internal sealed class FakeProductImageUpdateService : IProductImageUpdateService
{
    public enum Mode
    {
        Success,
        ValidationFailure,
        TransientFailure,
        ThrowException
    }

    public Mode CurrentMode { get; set; } = Mode.Success;

    public List<List<string>> Batches { get; } = new();

    public Task<bool> UpdateProductImagesBatchAsync(List<string> s3Keys, CancellationToken cancellationToken)
        => Task.FromResult(true);

    public Task<OperationResult<Shared.Contracts.Responses.UpdateProductImagesResponse>> UpdateProductImagesBatchAsyncResult(
        List<string> s3Keys,
        CancellationToken cancellationToken)
    {
        Batches.Add(new List<string>(s3Keys));

        return CurrentMode switch
        {
            Mode.Success => Task.FromResult(
                OperationResult<Shared.Contracts.Responses.UpdateProductImagesResponse>.Success(
                    new Shared.Contracts.Responses.UpdateProductImagesResponse())),
            Mode.ValidationFailure => Task.FromResult(
                OperationResult<Shared.Contracts.Responses.UpdateProductImagesResponse>.Failure(
                    "Validation",
                    "Validation error")),
            Mode.ThrowException => throw new InvalidOperationException("Simulated failure"),
            _ => Task.FromResult(
                OperationResult<Shared.Contracts.Responses.UpdateProductImagesResponse>.Failure(
                    "ServerError",
                    "Transient error"))
        };
    }
}

