# ImageDealer Solution

This solution contains two projects:

1. **ImageDealer** - A Windows Worker Service that monitors a folder, compresses images, and uploads them to S3
2. **S3UrlServer** - A .NET Core Web API that generates S3 presigned POST URLs for folder-level uploads

## Prerequisites

- .NET 10.0 SDK
- rustfs S3 Docker container (or MinIO) running locally
- Windows OS (for ImageDealer Worker Service)

## Setup

### 1. Start rustfs S3 Docker Container

```bash
docker run -p 9000:9000 -p 9001:9001 \
  -e "MINIO_ROOT_USER=minioadmin" \
  -e "MINIO_ROOT_PASSWORD=minioadmin" \
  minio/minio server /data --console-address ":9001"
```

Or if using rustfs:
```bash
# Adjust based on your rustfs S3 setup
```

### 2. Create S3 Bucket

Create a bucket named "images" (or update the configuration):

```bash
# Using MinIO client or AWS CLI configured for local endpoint
aws --endpoint-url http://localhost:9000 s3 mb s3://images
```

### 3. Configure S3UrlServer

Update `S3UrlServer/appsettings.json` or `appsettings.Development.json`:

```json
{
  "S3": {
    "Endpoint": "http://localhost:9000",
    "AccessKey": "minioadmin",
    "SecretKey": "minioadmin",
    "BucketName": "images"
  }
}
```

### 4. Configure ImageDealer

Update `ImageDealer/appsettings.json`:

```json
{
  "ImageDealer": {
    "BasePath": "C:\\Images",
    "S3UrlServerEndpoint": "http://localhost:5277",
    "CustomerId": "your-customer-id",
    "LineId": "your-line-id",
    "ProgramId": "your-program-id"
  }
}
```

Create the folder structure:
```
C:\Images\
 ├─ incoming\      // Place images here for processing
 ├─ processing\    // Auto-created
 ├─ compressed\    // Auto-created
 └─ failed\        // Auto-created
```

## Running

### S3UrlServer

```bash
cd S3UrlServer
dotnet run
```

The API will be available at `http://localhost:5277`

### ImageDealer

```bash
cd ImageDealer
dotnet run
```

Or install as a Windows Service:
```bash
# Publish the service
dotnet publish -c Release

# Install using sc.exe or a service installer
```

## API Usage

### Get Presigned Upload URL

```http
POST http://localhost:5277/api/url/get-upload-url
Content-Type: application/json

{
  "customerId": "customer1",
  "lineId": "line1",
  "programId": "program1"
}
```

Response:
```json
{
  "url": "http://localhost:9000/images",
  "fields": {
    "key": "customer1/line1/program1/",
    "policy": "...",
    "x-amz-algorithm": "...",
    "x-amz-credential": "...",
    "x-amz-date": "...",
    "x-amz-signature": "..."
  },
  "expiresAtUtc": "2026-01-29T12:00:00Z"
}
```

## Named Pipe Communication

ImageDealer exposes a Named Pipe (`ImageDealerPipe`) for UI communication.

### Commands

- `status` - Get current status and folder statistics
- `trigger-sync` - Manually trigger file processing

### Example Client Code

```csharp
using var pipe = new NamedPipeClientStream(".", "ImageDealerPipe", PipeDirection.InOut);
await pipe.ConnectAsync();

using var writer = new StreamWriter(pipe) { AutoFlush = true };
using var reader = new StreamReader(pipe);

await writer.WriteLineAsync("status");
var response = await reader.ReadLineAsync();
```

## Configuration Options

### ImageDealer

- `BasePath` - Root folder for image processing (default: `C:\Images`)
- `CompressionQuality` - JPEG quality 1-100 (default: 85)
- `MaxConcurrentCompressions` - Max parallel compressions (default: 2)
- `MaxConcurrentUploads` - Max parallel uploads (default: 2)
- `ProcessingIntervalMs` - How often to check for new files (default: 1000ms)
- `UploadRetryDelayMs` - Delay between upload retries (default: 5000ms)
- `MaxRetryAttempts` - Max upload retry attempts (default: 3)

## Architecture

### ImageDealer Workflow

1. Monitor `incoming` folder for new image files
2. Atomically move files to `processing` folder
3. Compress images to JPEG format
4. Move compressed images to `compressed` folder
5. Upload to S3 using presigned POST URLs
6. Delete files after successful upload
7. Move failed files to `failed` folder

### State Management

Files transition through folders:
- `incoming` → `processing` → `compressed` → (uploaded & deleted)
- On error: → `failed`

## Troubleshooting

### Images not uploading

1. Check S3UrlServer is running and accessible
2. Verify S3 endpoint configuration
3. Check network connectivity
4. Review logs for specific errors

### Compression failures

1. Verify source images are valid
2. Check disk space
3. Review compression quality settings

### Named Pipe connection issues

1. Ensure ImageDealer service is running
2. Check pipe name matches configuration
3. Verify permissions for pipe access
