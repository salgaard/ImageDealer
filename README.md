# ImageDealer

ImageDealer is a small, local image-processing suite with three projects in this repository:

- `ImageDealer` — background worker that watches an incoming folder, compresses images, and uploads them to S3 storage.
	- documentation: https://learn.microsoft.com/dotnet/core/extensions/workers
- `ImageDealerUI` — WPF desktop UI that connects to the worker over a named pipe to display status and control processing.
- `S3UrlServer` — minimal Web API that returns presigned POST policies used by the worker to upload files.


Projects:

- ImageDealer
  - `Program.cs` — host and service registrations.
  - `Services/BackgroundServices/NamedPipeServer.cs` — named pipe server that accepts client connections and handles commands (`status`, `start-auto`, `stop-auto`).
  - `Services/BackgroundServices/ImageDealerBackgroundService.cs` — background service that monitors folders and triggers processing.
  - `Services/FileProcessorService.cs` — orchestrates compress + upload pipeline.
  - `Services/ImageCompressionService.cs` — compresses images using NetVips (libvips .NET wrapper). documentation: https://github.com/kleisauke/net-vips
  - `Services/ProcessingController.cs` — controller to start/stop auto image processing.
  - `Services/S3UploadService.cs` — uploads files to S3 using presigned POST URL that it gets from the S3UrlServer.
  - `Models/JsonSerializationOptions.cs` — centralized JsonSerializerOptions that opt-in to reflection-based serialization via `DefaultJsonTypeInfoResolver` where needed.

- ImageDealerUI
  - `App.xaml.cs` — host builder and DI registration for the named pipe client.
  - `MainWindow.xaml(.cs)` — UI and status handling.
  - `Services/NamedPipeClient.cs` — connects to the server, sends commands and receives responses using the length-prefixed protocol.

- S3UrlServer
  - `Program.cs` — host and service registrations.
  - `Controllers/UrlController` - Api endpoint that generates presigned POST policies for S3 uploads.
  - `Services/S3Service.cs` - Service that interacts with AWS S3 to create presigned POST URL. https://docs.aws.amazon.com/AmazonS3/latest/userguide/using-presigned-url.html


ImageDealerUI communicates with ImageDealer over a local named pipe using a simple newline-delimited JSON protocol.
- Named pipes and .NET: https://learn.microsoft.com/dotnet/standard/io/how-to-use-named-pipes-for-network-interprocess-communication
- Default pipe name is `ImageDealerPipe` and can be changed in configuration.

Running locally (development)

1. Build the solution in Visual Studio or using `dotnet build` (targeting .NET 10).
2. start the minio with docker: 
   docker run -p 9000:9000 -p 9001:9001 --name minio -e MINIO_ROOT_USER=minioadmin -e MINIO_ROOT_PASSWORD=minioadmin minio/minio server /data --console-address ":9001"
3. Start the 3 projects: S3UrlServer, ImageDealer, ImageDealerUI.
4. Move images into C:\Images\incoming to test processing.


Configuration

- Worker configuration is modeled by `ImageDealer.Models.ImageDealerOptions` but settings in it are defaults and are overwritten by `appsettings.json`.
- UI configuration is in `appsettings.json`.
- S3UrlServer configuration is in `appsettings.json`.



Security and production thoughts

- Pipe ACLs: for production, configure pipe ACLs and service account permissions to ensure least privilege. Creating or changing pipe ACLs may require elevated privileges.
- Application-level auth: an optional `NamedPipeAuthToken` is supported for simple application-layer authentication. it does not replace OS-level ACLs.

