// App desktop TaskFlow: một cửa sổ mở giao diện do máy chủ TaskFlow chung phục vụ.
// Máy chủ (backend) lo dữ liệu và AI; app chỉ cần biết địa chỉ máy chủ.
const { app, BrowserWindow, Menu, Notification, ipcMain, shell } = require('electron')
const fs = require('fs')
const path = require('path')

const DEFAULT_SERVER = 'http://localhost:7000'
const configFile = () => path.join(app.getPath('userData'), 'config.json')

function readConfig() {
  try {
    return JSON.parse(fs.readFileSync(configFile(), 'utf8'))
  } catch {
    return {}
  }
}

function saveConfig(cfg) {
  fs.mkdirSync(path.dirname(configFile()), { recursive: true })
  fs.writeFileSync(configFile(), JSON.stringify(cfg, null, 2))
}

function normalize(url) {
  let u = String(url || '').trim()
  if (!u) return ''
  if (!/^https?:\/\//i.test(u)) u = 'http://' + u
  try {
    const parsed = new URL(u)
    if (!parsed.port && parsed.protocol === 'http:') parsed.port = '7000'
    return parsed.origin
  } catch {
    return ''
  }
}

// Gọi /api/ai/status để chắc đó là máy chủ TaskFlow và xem AI đã sẵn sàng chưa
async function checkServer(url) {
  const origin = normalize(url)
  if (!origin) return { ok: false, error: 'Địa chỉ không hợp lệ.' }
  try {
    const res = await fetch(`${origin}/api/ai/status`, { signal: AbortSignal.timeout(5000) })
    if (!res.ok) return { ok: false, error: `Máy chủ trả mã ${res.status}. Đây có phải máy chủ TaskFlow?` }
    const body = await res.json()
    if (body.app !== 'TaskFlow') return { ok: false, error: 'Đây không phải máy chủ TaskFlow.' }
    return { ok: true, origin, ai: body.ai, aiReady: body.ready, detail: body.detail }
  } catch {
    return { ok: false, error: `Không kết nối được ${origin}. Máy chủ đã bật chưa, có cùng mạng không?` }
  }
}

// Ô chọn ngày theo kiểu Việt Nam (30/12/2026), không phải tháng trước ngày sau
app.commandLine.appendSwitch('lang', 'vi')

// Windows chỉ hiện thông báo của app có mã định danh; bản cài dùng đúng appId trong package.json
app.setAppUserModelId(app.isPackaged ? 'vn.nt106.group12.taskflow' : process.execPath)

let win = null
// Giữ tham chiếu để thông báo không bị dọn trước khi người dùng bấm vào
const notifications = new Map()

function focusWindow() {
  if (!win) return
  if (win.isMinimized()) win.restore()
  win.show()
  win.focus()
}

// Trả về true khi Windows đã nhận thông báo
function showNotification({ id, title, body }) {
  if (!Notification.isSupported()) return false
  return new Promise((resolve) => {
    const n = new Notification({ title, body })
    notifications.delete(id)
    notifications.set(id, n)
    if (notifications.size > 50) notifications.delete(notifications.keys().next().value)
    n.on('show', () => resolve(true))
    n.on('failed', (_e, error) => {
      console.error('Không hiện được thông báo:', error)
      resolve(false)
    })
    n.on('click', () => {
      focusWindow()
      win?.webContents.send('taskflow:notify-click', id)
    })
    setTimeout(() => resolve(false), 5000)
    n.show()
  })
}

function showSetup(message) {
  const cfg = readConfig()
  win.loadFile(path.join(__dirname, 'setup.html'), {
    query: { server: cfg.serverUrl || DEFAULT_SERVER, message: message || '' },
  })
}

async function openServer() {
  const cfg = readConfig()
  if (!cfg.serverUrl) return showSetup()
  const status = await checkServer(cfg.serverUrl)
  if (!status.ok) return showSetup(status.error)
  win.loadURL(status.origin + '/')
}

function buildMenu() {
  Menu.setApplicationMenu(Menu.buildFromTemplate([
    {
      label: 'TaskFlow',
      submenu: [
        { label: 'Đổi máy chủ…', click: () => showSetup() },
        { label: 'Tải lại', accelerator: 'CmdOrCtrl+R', click: () => win?.webContents.reload() },
        { type: 'separator' },
        { label: 'Thoát', role: 'quit' },
      ],
    },
    {
      label: 'Xem',
      submenu: [
        { role: 'zoomIn', label: 'Phóng to' },
        { role: 'zoomOut', label: 'Thu nhỏ' },
        { role: 'resetZoom', label: 'Cỡ mặc định' },
        { type: 'separator' },
        { role: 'togglefullscreen', label: 'Toàn màn hình' },
        { role: 'toggleDevTools', label: 'Công cụ nhà phát triển' },
      ],
    },
  ]))
}

function createWindow() {
  win = new BrowserWindow({
    width: 1280,
    height: 820,
    minWidth: 900,
    minHeight: 600,
    title: 'TaskFlow',
    backgroundColor: '#0f1117',
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
    },
  })

  // Liên kết ra ngoài (không thuộc máy chủ TaskFlow) mở bằng trình duyệt mặc định
  const isOwn = (url) => {
    const server = readConfig().serverUrl
    return url.startsWith('file:') || (server && url.startsWith(normalize(server)))
  }
  win.webContents.setWindowOpenHandler(({ url }) => {
    if (!isOwn(url) && /^https?:/i.test(url)) shell.openExternal(url)
    return { action: 'deny' }
  })
  win.webContents.on('will-navigate', (e, url) => {
    if (!isOwn(url) && /^https?:/i.test(url)) {
      e.preventDefault()
      shell.openExternal(url)
    }
  })
  // Mất kết nối máy chủ khi đang mở: quay lại màn hình chọn máy chủ
  win.webContents.on('did-fail-load', (_e, code, desc, url, isMainFrame) => {
    if (isMainFrame && !url.startsWith('file:') && code !== -3) {
      showSetup(`Không mở được máy chủ (${desc}).`)
    }
  })

  openServer()
}

ipcMain.handle('taskflow:check', (_e, url) => checkServer(url))
ipcMain.handle('taskflow:connect', async (_e, url) => {
  const status = await checkServer(url)
  if (!status.ok) return status
  saveConfig({ ...readConfig(), serverUrl: status.origin })
  win.loadURL(status.origin + '/')
  return status
})

ipcMain.handle('taskflow:notify', (e, n) => {
  const server = normalize(readConfig().serverUrl)
  if (!server || e.senderFrame?.origin !== server) return false
  return showNotification({
    id: String(n?.id ?? '').slice(0, 64),
    title: String(n?.title ?? '').slice(0, 120),
    body: String(n?.body ?? '').slice(0, 400),
  })
})

if (!app.requestSingleInstanceLock()) {
  app.quit()
} else {
  app.on('second-instance', focusWindow)
  app.whenReady().then(() => {
    buildMenu()
    createWindow()
  })
  app.on('window-all-closed', () => app.quit())
}
