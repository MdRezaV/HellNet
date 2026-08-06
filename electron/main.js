const { app, BrowserWindow } = require('electron');
const path = require('path');
const { spawn } = require('child_process');

let backendProcess;
let mainWindow;

function startBackend() {
  const isDev = !app.isPackaged;
  
  if (isDev) {
    const backendDir = path.join(__dirname, '../src/backend');
    backendProcess = spawn('dotnet', ['run', '--project', backendDir], {
      cwd: backendDir,
      stdio: ['ignore', 'pipe', 'pipe']
    });
  } else {
    const backendDir = path.join(process.resourcesPath, 'backend');
    let backendExec;
    if (process.platform === 'win32') {
      backendExec = path.join(backendDir, 'Hell.Backend.exe');
    } else {
      backendExec = path.join(backendDir, 'Hell.Backend');
    }

    backendProcess = spawn(backendExec, {
      cwd: backendDir,
      stdio: ['ignore', 'pipe', 'pipe']
    });
  }

  backendProcess.stdout.on('data', (data) => console.log(`[Backend]: ${data}`));
  backendProcess.stderr.on('data', (data) => console.error(`[Backend Error]: ${data}`));
  backendProcess.on('close', (code) => console.log(`Backend exited with code ${code}`));
}

function createWindow() {
  mainWindow = new BrowserWindow({
    width: 1152,
    height: 864,
    webPreferences: {
      nodeIntegration: false,
      contextIsolation: true
    }
  });

  // Wait a bit for the backend to start
  setTimeout(() => {
    mainWindow.loadURL('http://localhost:5158');
  }, 3000);
}

app.whenReady().then(() => {
  startBackend();
  createWindow();
});

app.on('window-all-closed', () => {
  if (backendProcess) {
    backendProcess.kill();
  }
  if (process.platform !== 'darwin') app.quit();
});

app.on('quit', () => {
  if (backendProcess) {
    backendProcess.kill();
  }
});