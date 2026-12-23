<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { apiFetch } from '@/features/auth/services/api'
import ToggleSwitch from '../../components/ToggleSwitch.vue'
import { useToast } from '../../composables/useToast'

/* AI chạy nền của nhóm (mặc định tắt): tự phân tích việc, nhắc hạn mỗi sáng. Chỉ có ở nhóm trên máy chủ. */
const props = defineProps<{ groupId: string; canManage: boolean }>()
const toast = useToast()

interface Settings { autoAnalyze: boolean; deadlineDigest: boolean; digestHour: number }
const settings = ref<Settings | null>(null)
const saving = ref(false)
const onServer = computed(() => /^\d+$/.test(props.groupId))
const url = computed(() => `/projects/${props.groupId}/ai-settings`)

watch(url, async (u) => {
  settings.value = null
  if (!onServer.value) return
  try {
    const s = (await apiFetch(u)) as Settings
    if (u === url.value) settings.value = s
  } catch {
    // Máy chủ chưa có phần này hoặc không kết nối được: ẩn hai công tắc
  }
}, { immediate: true })

async function change(patch: Partial<Settings>): Promise<void> {
  if (!settings.value || saving.value) return
  saving.value = true
  const u = url.value
  try {
    const { autoAnalyze, deadlineDigest } = { ...settings.value, ...patch }
    const s = (await apiFetch(u, { method: 'PUT', body: JSON.stringify({ autoAnalyze, deadlineDigest }) })) as Settings
    if (u === url.value) settings.value = s
    toast.show('Đã lưu cài đặt AI.')
  } catch {
    toast.show('Chưa lưu được cài đặt AI.', 'error')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <section v-if="settings" class="gs-card" data-test="ai-background">
    <div class="gs-row">
      <div class="gs-row__text">
        <strong>Tự phân tích công việc</strong>
        <small>AI phân tích việc chưa xong của nhóm khi rảnh và điền giờ ước lượng nếu đang trống.</small>
      </div>
      <ToggleSwitch
        :model-value="settings.autoAnalyze" label="Tự phân tích công việc" :disabled="!canManage || saving"
        data-test="ai-auto-analyze" @update:model-value="change({ autoAnalyze: $event })"
      />
    </div>
    <div class="gs-row">
      <div class="gs-row__text">
        <strong>Nhắc hạn mỗi sáng</strong>
        <small>Từ {{ settings.digestHour }} giờ, Trợ lý AI đăng việc trễ và sắp đến hạn vào kênh công khai đầu tiên đã bật AI.</small>
      </div>
      <ToggleSwitch
        :model-value="settings.deadlineDigest" label="Nhắc hạn mỗi sáng" :disabled="!canManage || saving"
        data-test="ai-deadline-digest" @update:model-value="change({ deadlineDigest: $event })"
      />
    </div>
  </section>
</template>
