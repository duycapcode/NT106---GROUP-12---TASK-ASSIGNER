import type { Channel, ChannelCategory, Group } from './types'

/**
 * Công tắc tính năng của phần Nhóm.
 *
 * `voice` — Gọi thoại / chia sẻ màn hình: để dành cho bản mở rộng (cần backend WebRTC).
 * Khi tắt: kênh thoại bị ẩn khỏi giao diện (dữ liệu vẫn giữ nguyên) và không tạo mới được.
 * Đổi thành `true` để bật lại giao diện mô phỏng.
 */
export const FEATURES = {
  voice: false,
}

/** Kênh thoại không hiện trên giao diện khi tính năng gọi thoại đang tắt. */
export function isHiddenChannel(channel: Pick<Channel, 'type'>): boolean {
  return channel.type === 'voice' && !FEATURES.voice
}

/** Danh mục chỉ chứa kênh đang ẩn thì ẩn luôn; danh mục trống thật sự vẫn hiện. */
export function shownCategories(group: Pick<Group, 'categories' | 'channels'>): ChannelCategory[] {
  return group.categories.filter((cat) => {
    const inside = group.channels.filter((c) => c.categoryId === cat.id)
    return !inside.length || inside.some((c) => !isHiddenChannel(c))
  })
}

export const VOICE_SOON_MESSAGE = 'Gọi thoại là tính năng mở rộng, sẽ có trong phiên bản sau.'
