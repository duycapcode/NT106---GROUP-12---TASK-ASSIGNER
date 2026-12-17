const FALLBACK_TZ = 'Asia/Ho_Chi_Minh'

const formatterCache = new Map<string, Intl.DateTimeFormat>()

function getFormatter(zone: string): Intl.DateTimeFormat {
  let fmt = formatterCache.get(zone)
  if (!fmt) {
    fmt = new Intl.DateTimeFormat('en-CA', {
      timeZone: zone,
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
      hourCycle: 'h23',
    })
    formatterCache.set(zone, fmt)
  }
  return fmt
}

export function safeTimezone(zone?: string | null): string {
  const candidate = zone?.trim()
  if (candidate) {
    try {
      new Intl.DateTimeFormat('en-US', { timeZone: candidate })
      return candidate
    } catch {
      /* fallback */
    }
  }
  try {
    const local = Intl.DateTimeFormat().resolvedOptions().timeZone
    if (local) {
      new Intl.DateTimeFormat('en-US', { timeZone: local })
      return local
    }
  } catch {
    /* fallback */
  }
  return FALLBACK_TZ
}

function formatPartsInZone(date: Date, zone: string): {
  year: number
  month: number
  day: number
  hour: number
  minute: number
  second: number
  date: string
  time: string
} {
  const validZone = safeTimezone(zone)
  const parts = getFormatter(validZone).formatToParts(date)
  const map: Record<string, string> = {}
  for (const p of parts) {
    if (p.type !== 'literal') map[p.type] = p.value
  }
  const hourStr = map.hour === '24' ? '00' : (map.hour ?? '00')
  const minuteStr = map.minute ?? '00'
  const secondStr = map.second ?? '00'
  const yearStr = map.year ?? '1970'
  const monthStr = map.month ?? '01'
  const dayStr = map.day ?? '01'

  return {
    year: Number(yearStr),
    month: Number(monthStr),
    day: Number(dayStr),
    hour: Number(hourStr),
    minute: Number(minuteStr),
    second: Number(secondStr),
    date: `${yearStr}-${monthStr}-${dayStr}`,
    time: `${hourStr}:${minuteStr}`,
  }
}

export function todayInTimezone(zone: string, now = new Date()): string {
  return formatPartsInZone(now, zone).date
}

export function utcIsoToZonedParts(iso: string, zone: string): { date: string; time: string } {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return { date: '', time: '' }
  const parts = formatPartsInZone(d, zone)
  return { date: parts.date, time: parts.time }
}

/**
 * Quy đổi ngày (YYYY-MM-DD) và giờ (HH:mm) tại múi giờ `zone` sang chuỗi ISO UTC.
 * Chạy 2 vòng chỉnh offset để xử lý chính xác qua các mốc chuyển DST.
 */
export function zonedLocalToUtcIso(date: string, time: string, zone: string): string {
  const [y, m, d] = date.split('-').map(Number)
  const [hh, mm] = time.split(':').map(Number)
  const targetUtcMs = Date.UTC(y, (m || 1) - 1, d || 1, hh || 0, mm || 0, 0, 0)
  const validZone = safeTimezone(zone)

  let guessMs = targetUtcMs
  for (let i = 0; i < 2; i++) {
    const zoned = formatPartsInZone(new Date(guessMs), validZone)
    const zonedAsUtcMs = Date.UTC(zoned.year, zoned.month - 1, zoned.day, zoned.hour, zoned.minute, 0, 0)
    const diff = targetUtcMs - zonedAsUtcMs
    guessMs += diff
    if (diff === 0) break
  }

  return new Date(guessMs).toISOString()
}

export function eventDisplayInTimezone(
  ev: { startAt?: string; endAt?: string; date: string; start: string; end: string },
  zone: string,
): { date: string; start: string; end: string; endDate: string; crossesMidnight: boolean } {
  if (!ev.startAt || !ev.endAt) {
    return {
      date: ev.date,
      start: ev.start,
      end: ev.end,
      endDate: ev.date,
      crossesMidnight: false,
    }
  }
  const s = utcIsoToZonedParts(ev.startAt, zone)
  const e = utcIsoToZonedParts(ev.endAt, zone)
  if (!s.date || !e.date) {
    return {
      date: ev.date,
      start: ev.start,
      end: ev.end,
      endDate: ev.date,
      crossesMidnight: false,
    }
  }
  return {
    date: s.date,
    start: s.time,
    end: e.time,
    endDate: e.date,
    crossesMidnight: e.date > s.date,
  }
}
