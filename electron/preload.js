const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('electronAPI', {
  openFolder: () => ipcRenderer.invoke('open-workspace'),
  getInitialWorkspace: () => ipcRenderer.invoke('get-initial-workspace'),
  onOpenWorkspacePath: (callback) => ipcRenderer.on('open-workspace-path', (_, dir) => callback(dir)),
  clipboard: {
    writeText: (text) => ipcRenderer.invoke('clipboard-write-text', text),
    readText: () => ipcRenderer.invoke('clipboard-read-text')
  }
});