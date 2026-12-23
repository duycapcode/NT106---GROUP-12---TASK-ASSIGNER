// Chỉ màn hình chọn máy chủ (setup.html, file cục bộ) dùng được hai hàm này.
const { contextBridge, ipcRenderer } = require('electron')

if (location.protocol === 'file:') {
  contextBridge.exposeInMainWorld('taskflowDesktop', {
    check: (url) => ipcRenderer.invoke('taskflow:check', url),
    connect: (url) => ipcRenderer.invoke('taskflow:connect', url),
  })
}
