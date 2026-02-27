## Production Deployment (Currently only for testing purposes still, using the testing pc at office)
*(Refer to [Service README.md](https://github.com/trivision-christian/ImageDealer/blob/main/ImageDealer/README.md) and [UI README.md](https://github.com/trivision-christian/ImageDealer/blob/main/ImageDealerUI/README.md) for deployment instructions of the Worker Service and the UI respectively.)*

Keycloak, S3UrlAPI, PostgreSQL and Hasura should be running and accessible with correct configuration in ImageDealer Service for the ImageDealer service to work properly.

---

# Image Management System

Automated image compression and synchronization system for product images from vision computers to Amazon S3. 

---

## Requirements

### Prerequisites

To build and run this solution, you need:

#### 1. .NET SDK
- **.NET 10.0 SDK** or later
- Download from: https://dotnet.microsoft.com/download/dotnet/10.0
- Verify installation: `dotnet --version`

#### 2. Operating System
- **Windows** (required for the WPF UI project)
- Windows 10/11 or Windows Server 2016+ recommended

#### 3. IDE (Recommended)
Choose one:
- **Visual Studio 2022/2026** (v17.13+) with:
  - .NET desktop development workload
  - ASP.NET and web development workload
- **Visual Studio Code** with C# Dev Kit extension

#### 4. Docker Desktop
- Required for running MinIO and other containerized services
- Download from: https://www.docker.com/products/docker-desktop

#### 5. Keycloak Access
- Valid Keycloak username and password
- Required for authentication

#### 6. Access to PI repository
- Clone the repo and use the branch: christian/imagedealer-sandbox

## Getting Started

### Setup Instructions

1. **Clone the repository**
```bash
   git clone https://github.com/trivision-christian/ImageDealer.git
```

2. **Configure Keycloak Production Line credentials**
   
   Create a file at the root folder of the repository named `keycloak_secrets.txt`(ignored by git) and add the following lines:
```
   username: <keycloak username>
   password: <keycloak password>
```

3. **Start the MinIO container**
   
   PowerShell:
```powershell
   docker run `
     -p 9000:9000 `
     -p 9001:9001 `
     --name minio `
     -e MINIO_ROOT_USER=minioadmin `
     -e MINIO_ROOT_PASSWORD=minioadmin `
     minio/minio server /data --console-address ":9001"
```

4. **Start the PI containers**
   - in the christian/imagedealer-sandbox branch
   - in the root folder of the repository, run: 
        - nu ./scripts/start_containers.nu
        - wait until the containers are fully up and running
        - nu ./scripts/import_to_containers.nu

5. **Open the solution in Visual Studio**
   
   Open the `.sln` file from the project root directory.

7. **Ensure Testing is Enabled**

   The easiest way to test the solution locally, is to enable testing in the `appsettings.Development.json` file of the ImageDealer project:
   ```
       "Testing": {
        "Enabled": true
   ```
   This will make the ImageDealer copy images from the TestImages folder into the incoming folder for processing, with an interval chosen in config file as well.

6. **Build the solution**
   
   Build the solution in Visual Studio (`Ctrl+Shift+B`).

7. **Configure startup projects**
   
   - Right-click the Solution in Solution Explorer
   - Select **"Configure Startup Projects..."**
   - Choose **"Multiple startup projects"**
   - Set the startup order:
     1. `S3UrlServer` - Start
     2. `ImageDealer` - Start
     3. `ImageDealerUI` - Start

8. **Run the solution**
   
   Press `F5` to start debugging.

9. **Test the image processing**
   
   - Watch them get automatically compressed and uploaded to S3 (MinIO)
   - Monitor the service status in the UI
   - Access the MinIO console at http://localhost:9001
     - Username: `minioadmin`
     - Password: `minioadmin`
   - View uploaded images in the `images` bucket
   - Check hasura : [hasura test product search](http://localhost:9695/console/data/default/schema/public/tables/products/browse?filter=customer_id%3B%24eq%3B7&filter=line_id%3B%24eq%3B113&filter=time%3B%24eq%3B2026-02-08T23%3A58%3A55.003%2B00%3A00&filter=product_type_name%3B%24eq%3BTest+Product) and see the images field populated with S3 URLs


## Table of Contents

- [Overview](#overview)
- [Background](#background)
- [Requirements](#requirements)
- [Architecture](#architecture)
- [Technical Challenges](#technical-challenges)
- [Storage Optimization](#storage-optimization)

---

## Overview

This system automatically compresses and synchronizes product images from customer vision computers to Amazon S3. Implemented as a Windows service, it runs offline 24/7 and compresses images saved by the inspection program. When internet connectivity and sufficient resources are available, images are automatically uploaded to S3 using presigned URLs retrieved from an API. The storage strategy is designed to handle millions of images cost-effectively.

---

## Background

Users of the PI platform can currently view production and quality data but lack access to the underlying images. This system addresses that gap by automatically synchronizing images from vision computers to cloud storage, making them available in the PI platform alongside existing data.

---

## Requirements

### Windows Service

**Directory Structure:**
```
C:\ImageManagement\
├─ incoming/      # Raw images from inspection in any format
├─ processing/    # Images under compression
├─ compressed/    # Finished JPEG files ready for upload
└─ failed/        # Images where compression failed
```

**Functionality:**

- Monitor `incoming/` for new images
- Compress images to JPEG for low latency and CPU usage
- Run offline and handle network interruptions
- Automatically synchronize when internet is available
- Minimize impact on critical vision processes
- Authenticate with Keycloak to obtain JWT token (containing line-id and customer-id)
- Retrieve S3 presigned URLs from API
- Monitor `compressed/` and upload images directly to S3 using presigned URLs

### Inspection Program

- Save images to `C:\ImageManagement\incoming/`
- Naming convention: `{timestamp}_{lane_id}_{cavity_id}.*`

### API

- Provide central endpoint for all Image Windows Services to retrieve presigned URLs
- Grant upload permissions without direct S3 authentication
- Authenticate with Amazon S3 to generate presigned URLs

---

## Architecture

### Technology Stack

| Component | Technology | Rationale |
|-----------|-----------|-----------|
| Windows Service | .NET Worker Service | Continuous operation, asynchronous programming, resource control |
| UI | .NET WPF | Status display, touch-optimized, manual control |
| Service-UI Integration | Named Pipes | Efficient and secure IPC between Worker Service and UI |
| Signed URL API | .NET Core Web API | RESTful API design |
| Cloud Storage | Amazon S3 | Scalable, reliable storage with presigned URLs for secure access |

The separation of Worker Service and UI ensures that operations are independent of user interaction. Named Pipes provide a lightweight interface for status monitoring and control. S3 ensures scalable and secure access via presigned URLs.

---

## Technical Challenges

- Stable offline operation and network interruption handling
- Controlled resource consumption to avoid impacting critical vision processes
- Managing limited local storage capacity
- Cost optimization for millions of images

---

## Storage Optimization

### S3 Storage Tiers

When storing millions of images, storage costs can be optimized using S3 Storage Tiers and lifecycle policies:

| Storage Class | Access Pattern | Price / GB / Month |
|--------------|----------------|-------------------|
| Standard | Frequent access | $0.023 |
| Standard-IA | Infrequent access | $0.0125 |
| Glacier Instant Retrieval | Rare, fast retrieval | $0.004–0.005 |
| Glacier Deep Archive | Long-term archive | $0.00099 |

**Lifecycle Strategy:**

- 0–30 days: Standard
- 30–90 days: Standard-IA
- 90–180 days: Glacier Instant Retrieval
- 180+ days: Glacier Deep Archive

**Example:**  
1,000,000 images at 500 KB each (~500 GB) in Deep Archive costs approximately $0.50/month, representing a 95% savings compared to Standard storage.

### JPEG Recompression

Images can be recompressed from Q90+ to Q82–85 without visible quality loss, typically reducing file size by 20–35%.

**Process (using AWS Batch + EC2 Spot):**

1. List S3 objects
2. Download batch
3. Strip metadata (EXIF, ICC)
4. Recompress with libjpeg-turbo/mozjpeg
5. Upload back to S3
6. Delete temporary files

**Cost Estimate:**

- 1,000,000 images × 10 ms per image = ~2.8 CPU hours
- EC2 Spot (8 vCPU) runtime: ~20 minutes at $0.30–0.50
- S3 GET + PUT requests: ~$5–10
- **Total one-time cost: $10–15**

### Results

- Smaller file sizes reduce ongoing S3 costs
- Automated tiering minimizes administration overhead
- Low one-time recompression cost with break-even in a few months
- Combined recompression and lifecycle management provides approximately 95% cost savings
- Future consideration: JPEG XL for additional optimization if compatibility requirements allow

---
