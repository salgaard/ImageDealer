# ImageDealer UI (WPF)

This repository contains the Graphical User Interface (GUI) for the **ImageDealer** system. The UI allows users to monitor service status and start and stop image processing.

---

## 🏗 Build & Preparation (Local PC)

1.  **Open Terminal** in the root solution directory: `C:\Users\user\source\repos\ImageDealer`
2.  **Run the Publish command**:
    ```powershell
    dotnet publish .\ImageDealerUI\ImageDealerUI.csproj -c Release
    ```
3.  **Locate the Output**: The compiled files will be in:
    `...\ImageDealerUI\bin\Release\net10.0-windows\publish\`

---

## 📁 Installation (Target/Production PC)

### 1. Manual File Placement
Copy the contents of the UI `publish` folder to the following directory:
`C:\TriVision\ImageDealer\UI\`

### 2. Dependencies
* **.NET 10 Desktop Runtime**: This must be installed for the UI to launch. 
    * *Note: If you have already run the `deploy_script.ps1` for the Service, this is already installed. refer to `C:\Users\user\source\repos\ImageDealer\ImageDealer\README.md` for instructions.*

---

## 🚀 How to Run

Unlike the Service, the UI is a standard desktop application.

1.  Navigate to `C:\TriVision\ImageDealer\UI\`
2.  Double-click **`ImageDealerUI.exe`**.
3.  **Optional**: Right-click `ImageDealerUI.exe` -> *Send to* -> *Desktop (create shortcut)* for easier access.

---

## 🔍 Key Features
* **Real-time Monitoring**: Connects to the local `ImageDealer` service to display live status.
* **Control**: Start or stop the processing of images.

---

## 🛠 Troubleshooting

| Issue | Solution |
| :--- | :--- |
| **App won't launch** | Ensure **.NET 10 Desktop Runtime** is installed. |
| **Service Status: Unknown** | Ensure the **ImageDealer Service** is installed and running. |
| **Permission Errors** | Ensure the user has "Read" access to the `ImageDealerUI` folder. |

---

## 📁 Directory Structure
To ensure the UI can find the service configurations (if shared), the following structure is recommended:
```text
C:\Program Files\TriVision\ImageDealer\
├── Service\          <-- (ImageDealer Service)
└── ImageDealerUI\    <-- (This Application)