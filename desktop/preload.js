const { contextBridge, ipcRenderer } = require('electron')

// Chỉ màn hình chọn máy chủ (setup.html, file cục bộ) dùng được hai hàm này.
if (location.protocol === 'file:') {
  contextBridge.exposeInMainWorld('taskflowDesktop', {
    check: (url) => ipcRenderer.invoke('taskflow:check', url),
    connect: (url) => ipcRenderer.invoke('taskflow:connect', url),
  })
} else {
  // Giao diện TaskFlow: hiện thông báo của Windows (main.js kiểm tra lại địa chỉ trang gọi)
  contextBridge.exposeInMainWorld('taskflowNotify', {
    show: (n) => ipcRenderer.invoke('taskflow:notify', n),
    onClick: (fn) => ipcRenderer.on('taskflow:notify-click', (_e, id) => fn(id)),
  })
}
