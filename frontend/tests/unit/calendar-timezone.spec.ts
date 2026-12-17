import { describe, expect, it } from 'vitest'
import {
  eventDisplayInTimezone,
  safeTimezone,
  todayInTimezone,
  utcIsoToZonedParts,
  zonedLocalToUtcIso,
} from '@/features/workspace/calendar/timezone'

describe('Múi giờ Lịch', () => {
  it('chuyển đổi chính xác giữa UTC, Asia/Ho_Chi_Minh và Asia/Tokyo', () => {
    const utcIso = zonedLocalToUtcIso('2026-12-20', '09:00', 'Asia/Ho_Chi_Minh')
    expect(utcIso).toBe('2026-12-20T02:00:00.000Z')

    expect(utcIsoToZonedParts(utcIso, 'Asia/Ho_Chi_Minh')).toEqual({ date: '2026-12-20', time: '09:00' })
    expect(utcIsoToZonedParts(utcIso, 'Asia/Tokyo')).toEqual({ date: '2026-12-20', time: '11:00' })
    expect(utcIsoToZonedParts(utcIso, 'UTC')).toEqual({ date: '2026-12-20', time: '02:00' })
  })

  it('nhận diện sự kiện qua nửa đêm khi chiếu sang múi giờ khác', () => {
    const startAt = zonedLocalToUtcIso('2026-12-20', '21:30', 'Asia/Ho_Chi_Minh')
    const endAt = zonedLocalToUtcIso('2026-12-20', '23:00', 'Asia/Ho_Chi_Minh')

    const tokyo = eventDisplayInTimezone({ startAt, endAt, date: '', start: '', end: '' }, 'Asia/Tokyo')
    expect(tokyo).toEqual({
      date: '2026-12-20',
      start: '23:30',
      end: '01:00',
      endDate: '2026-12-21',
      crossesMidnight: true,
    })

    const vn = eventDisplayInTimezone({ startAt, endAt, date: '', start: '', end: '' }, 'Asia/Ho_Chi_Minh')
    expect(vn.crossesMidnight).toBe(false)
    expect(vn.date).toBe('2026-12-20')
  })

  it('tính đúng ngày hôm nay theo múi giờ và fallback khi múi giờ không hợp lệ', () => {
    const fixedNow = new Date('2026-12-20T22:00:00.000Z')
    expect(todayInTimezone('UTC', fixedNow)).toBe('2026-12-20')
    expect(todayInTimezone('Asia/Ho_Chi_Minh', fixedNow)).toBe('2026-12-21')

    const fallback = safeTimezone('Invalid/Zone_Name')
    expect(fallback).toBeTruthy()
    expect(fallback).not.toBe('Invalid/Zone_Name')
  })
})
