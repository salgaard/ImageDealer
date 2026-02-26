# ImageDealer Service Deployment

This repository handles the production deployment for the **ImageDealer Service**. 

---

## 🏗 Build & Preparation (Local PC)

1.  **Configuration**: Correct any necessary configuration settings in the `appsettings.json` file (e.g., Keycloak URL and API URL) before deployment.
2.  **Open Terminal** in the root solution directory: `C:\Users\user\source\repos\ImageDealer`
3.  **Run the Publish command**:
    ```powershell
    dotnet publish .\ImageDealer\ImageDealer.csproj -c Release
    ```
4.  **Locate the Output**: The compiled files will be in:
    `...\ImageDealer\bin\Release\net10.0\publish\`

---

## 📁 Prerequisites (Target/Production PC)

1.  **Manual File Placement**: 
    * Copy the **contents** of the `publish` folder mentioned above to:
      `C:\TriVision\ImageDealer\Service\`
    * Copy the **`deploy_script.ps1`** from your `C:\Users\user\source\repos\ImageDealer\scripts` folder to the target PC (this file is not part of the publish output).
2.  **keycloak_secrets.txt**: Ensure this file is also present/created on the target machine with valid username and password in the `C:\Trivision\ImageDealer` folder.
3.  **Internet Connection**: Required to download the .NET 10 Desktop Runtime.

---

## 🚀 Deployment Steps

### 1. Verify Directory Structure
Ensure your files are organized as follows on the target machine:
* **Service Executable**: `C:\TriVision\ImageDealer\Service\ImageDealer.exe`
* **Deployment Script**: Located anywhere (e.g., Desktop or inside the TriVision folder).

### 2. Run the Deployment
1.  Open **PowerShell (Admin)**.
2.  Navigate to the folder where you placed `deploy_script.ps1`.
3.  Execute the script:
    ```powershell
    Set-ExecutionPolicy Bypass -Scope Process -Force
    .\deploy_script.ps1
    ```

---

## 🔍 What the Script Does
* **Pre-flight Check**: Validates the path `...\Service\ImageDealer.exe`.
* **Runtime Sync**: Downloads and installs the **.NET 10 Desktop Runtime** (supports both the Service and the optional UI).
* **Security**: Grants the Windows `SYSTEM` account Full Control over the Service folder.
* **Service Registration**: Creates and starts the Windows Service automatically.

---

## 🛠 Service Management
Use these commands in an Admin PowerShell for manual control:

* **Check Status**: `Get-Service ImageDealer`
* **Restart Service**: `Restart-Service ImageDealer`
* **Stop Service**: `Stop-Service ImageDealer`
* **Delete Service**: `sc.exe delete ImageDealer`
* **Start Service**: `sc.exe start ImageDealer`
* **Query Service**: `sc.exe query ImageDealer`

---

## 🖥 Optional: UI Deployment
*(Refer to the `...\ImageDealerUI\README.md` file for instructions)*
The **ImageDealerUI** is a separate, optional component. If needed, publish it separately and place it in:
`C:\TriVision\ImageDealer\UI\`
*(Note: The deployment script already installs the Desktop Runtime required for the UI to run.)*

---

## 📁 Recommended Directory Structure

```text
C:\TriVision\ImageDealer\
├── Service\          <-- (ImageDealer Service)
└── UI\    <-- (This Application)