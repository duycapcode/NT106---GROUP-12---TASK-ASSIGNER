<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { resolveAvatarUrl } from '@/services/UserService'
import AppIcon from '@/shared/components/AppIcon.vue'
import type { Group } from '../types'

const props = withDefaults(defineProps<{ group: Pick<Group, 'name' | 'color' | 'icon' | 'avatarUrl'>; size?: number }>(), { size: 48 })

const imgError = ref(false)
const avatarSrc = computed(() => resolveAvatarUrl(props.group.avatarUrl))
watch(avatarSrc, () => {
  imgError.value = false
})

const initials = computed(() =>
  props.group.name
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((w) => w[0])
    .join('')
    .toUpperCase(),
)
</script>

<template>
  <span class="gi" :style="{ '--s': `${size}px`, '--c': group.color }">
    <img v-if="avatarSrc && !imgError" :src="avatarSrc" :alt="group.name" class="gi__img" @error="imgError = true" />
    <AppIcon v-else-if="group.icon" :name="group.icon" :size="Math.round(size * 0.46)" :stroke-width="2" />
    <template v-else>{{ initials }}</template>
  </span>
</template>

<style scoped>
.gi {
  display: grid;
  flex: none;
  place-items: center;
  width: var(--s);
  height: var(--s);
  overflow: hidden;
  border-radius: calc(var(--s) * 0.32);
  background: linear-gradient(140deg, color-mix(in srgb, var(--c) 72%, #fff), var(--c));
  color: #fff;
  font-size: calc(var(--s) * 0.34);
  font-weight: 800;
  letter-spacing: 0.02em;
  text-shadow: 0 1px 2px rgb(0 0 0 / 0.2);
}

.gi__img {
  display: block;
  width: 100%;
  height: 100%;
  object-fit: cover;
}
</style>
