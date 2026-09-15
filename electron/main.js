const { app, BrowserWindow, Menu, clipboard, dialog, ipcMain, session } = require('electron');
const path = require('path');
const fs = require('fs');
const { spawn } = require('child_process');
const http = require('http');
const net = require('net');

// First CLI directory argument is the workspace to open (`hell .`).
// In dev, argv[0] is the electron binary and argv[1] is the app dir;
// packaged, argv[0] is the AppImage/binary itself.
function workspaceArgFromArgv(argv) {
  const args = argv.slice(app.isPackaged ? 1 : 2);
  for (const arg of args) {
    if (arg.startsWith('-')) continue;
    const resolved = path.resolve(arg);
    try {
      if (fs.statSync(resolved).isDirectory()) return resolved;
    } catch { /* not a directory — keep looking */ }
  }
  return null;
}

let initialWorkspace = workspaceArgFromArgv(process.argv);

const gotLock = app.requestSingleInstanceLock();
if (!gotLock) {
  app.quit();
} else {
  app.on('second-instance', (_, argv) => {
    const dir = workspaceArgFromArgv(argv);
    if (mainWindow) {
      if (mainWindow.isMinimized()) mainWindow.restore();
      mainWindow.focus();
      if (dir) mainWindow.webContents.send('open-workspace-path', dir);
    } else if (dir) {
      initialWorkspace = dir;
    }
  });
}

const originalStderrWrite = process.stderr.write.bind(process.stderr);
process.stderr.write = (chunk, encoding, callback) => {
  const str = typeof chunk === 'string' ? chunk : (chunk && chunk.toString ? chunk.toString() : '');
  if (str.includes('wayland_wp_color_manager.cc')) {
    return;
  }
  return originalStderrWrite(chunk, encoding, callback);
};

let backendProcess;
let viteProcess;
let mainWindow;
let backendPort;
let vitePort;

function getFreePort() {
  return new Promise((resolve, reject) => {
    const srv = net.createServer();
    srv.listen(0, '127.0.0.1', () => {
      const port = srv.address().port;
      srv.close(() => resolve(port));
    });
    srv.on('error', reject);
  });
}

function startBackend(port) {
  const isDev = !app.isPackaged;
  
  if (isDev) {
    const backendDir = path.join(__dirname, '../src/backend');
    backendProcess = spawn('dotnet', ['run', '--project', backendDir, '--launch-profile', 'electron', '--urls', `http://localhost:${port}`], {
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

    backendProcess = spawn(backendExec, ['--urls', `http://localhost:${port}`], {
      cwd: backendDir,
      stdio: ['ignore', 'pipe', 'pipe']
    });
  }

  backendProcess.stdout.on('data', (data) => console.log(`[Backend]: ${data}`));
  backendProcess.stderr.on('data', (data) => console.error(`[Backend Error]: ${data}`));
  backendProcess.on('close', (code) => console.log(`Backend exited with code ${code}`));
}

function startViteDevServer(port) {
  const frontendDir = path.join(__dirname, '../src/frontend');
  viteProcess = spawn('npx', ['vite', '--port', String(port), '--strictPort'], {
    cwd: frontendDir,
    stdio: ['ignore', 'pipe', 'pipe'],
    shell: true
  });

  viteProcess.stdout.on('data', (data) => console.log(`[Vite]: ${data}`));
  viteProcess.stderr.on('data', (data) => console.error(`[Vite Error]: ${data}`));
  viteProcess.on('close', (code) => console.log(`Vite exited with code ${code}`));
}

function waitForServer(url, timeout = 30000) {
  return new Promise((resolve, reject) => {
    const start = Date.now();
    const check = () => {
      const req = http.get(url, () => {
        resolve();
      });
      req.on('error', () => {
        if (Date.now() - start > timeout) {
          reject(new Error(`Timed out waiting for ${url}`));
        } else {
          setTimeout(check, 100);
        }
      });
    };
    check();
  });
}

function createWindow() {
  mainWindow = new BrowserWindow({
    width: 1152,
    height: 864,
    show: false,
    autoHideMenuBar: true,
    icon: path.join(__dirname, 'build/icon.png'),
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false
    }
  });

  mainWindow.once('ready-to-show', () => mainWindow.show());

  mainWindow.webContents.session.setSpellCheckerEnabled(true);
  mainWindow.webContents.session.setSpellCheckerLanguages(['en-US']);
  mainWindow.webContents.on('context-menu', (event, params) => {
    const menuItems = [];
    if (params.misspelledWord) {
      for (const suggestion of params.dictionarySuggestions.slice(0, 5)) {
        menuItems.push({
          label: suggestion,
          click: () => mainWindow.webContents.replaceMisspelling(suggestion)
        });
      }
      menuItems.push({
        label: 'Add to dictionary',
        click: () => mainWindow.webContents.session.addWordToSpellCheckerDictionary(params.misspelledWord)
      });
      menuItems.push({ type: 'separator' });
    }
    menuItems.push(
      { label: 'Cut', role: 'cut', enabled: params.editFlags.canCut },
      { label: 'Copy', role: 'copy', enabled: params.editFlags.canCopy },
      { label: 'Paste', role: 'paste', enabled: params.editFlags.canPaste }
    );
    Menu.buildFromTemplate(menuItems).popup();
  });

  const isDev = !app.isPackaged;

  if (isDev) {
    // In dev, load the Vite dev server for hot reload
    waitForServer(`http://localhost:${vitePort}`)
      .then(() => {
        mainWindow.loadURL(`http://localhost:${vitePort}`);
      })
      .catch((err) => {
        console.error(err.message);
        mainWindow.loadURL('data:text/html,<h1>Vite dev server failed to start</h1>');
      });
  } else {
    // In production, wait for backend then load it
    waitForServer(`http://localhost:${backendPort}`)
      .then(() => {
        mainWindow.loadURL(`http://localhost:${backendPort}`);
      })
      .catch((err) => {
        console.error(err.message);
        mainWindow.loadURL('data:text/html,<h1>Backend failed to start</h1>');
      });
  }
}

ipcMain.handle('open-workspace', async () => {
  const result = await dialog.showOpenDialog({ properties: ['openDirectory'] });
  if (result.canceled || result.filePaths.length === 0) return null;
  return result.filePaths[0];
});

ipcMain.handle('get-initial-workspace', async () => initialWorkspace);

ipcMain.handle('clipboard-write-text', async (_, text) => {
  clipboard.writeText(text);
});

ipcMain.handle('clipboard-read-text', async () => {
  return clipboard.readText();
});

app.whenReady().then(async () => {
  session.defaultSession.setPermissionRequestHandler((webContents, permission, callback) => {
    if (permission === 'clipboard-sanitized-write' || permission === 'clipboard-read') {
      callback(true);
    } else {
      callback(false);
    }
  });

  const isDev = !app.isPackaged;

  if (isDev) {
    const externalBackendPort = process.env.BACKEND_PORT ? parseInt(process.env.BACKEND_PORT, 10) : null;

    if (externalBackendPort) {
      backendPort = externalBackendPort;
      console.log(`Using external backend on port ${backendPort}`);
      await waitForServer(`http://localhost:${backendPort}`);
    } else {
      [backendPort, vitePort] = await Promise.all([getFreePort(), getFreePort()]);
      process.env.BACKEND_PORT = String(backendPort);
      startBackend(backendPort);
      await waitForServer(`http://localhost:${backendPort}`);
    }

    vitePort = vitePort || await getFreePort();
    startViteDevServer(vitePort);
  } else {
    backendPort = await getFreePort();
    startBackend(backendPort);
  }

  createWindow();
});

app.on('window-all-closed', () => {
  if (viteProcess) viteProcess.kill();
  if (backendProcess) backendProcess.kill();
  if (process.platform !== 'darwin') app.quit();
});

app.on('quit', () => {
  if (viteProcess) viteProcess.kill();
  if (backendProcess) backendProcess.kill();
});