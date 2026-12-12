<script setup lang="ts">
import { onBeforeUnmount, onMounted } from 'vue'

defineProps<{
  title: string
  message: string
  confirmLabel: string
  danger?: boolean
  cancelLabel?: string
  secondaryLabel?: string
  secondaryDanger?: boolean
  error?: string | null
}>()

const emit = defineEmits<{
  (event: 'confirm'): void
  (event: 'secondary'): void
  (event: 'cancel'): void
}>()

function onKeydown(event: KeyboardEvent) {
  if (event.key === 'Escape') {
    emit('cancel')
  }
}

onMounted(() => window.addEventListener('keydown', onKeydown))
onBeforeUnmount(() => window.removeEventListener('keydown', onKeydown))
</script>

<template>
  <div
    class="fixed inset-0 z-[60] flex items-center justify-center bg-black/60 p-6"
    @click.self="emit('cancel')"
  >
    <div
      class="w-full max-w-sm rounded-xl border border-border bg-card p-5 shadow-2xl"
      role="dialog"
      aria-modal="true"
    >
      <h2 class="text-sm font-semibold">{{ title }}</h2>
      <p class="mt-2 whitespace-pre-wrap text-xs leading-relaxed text-muted-foreground">
        {{ message }}
      </p>
      <p v-if="error" class="mt-2 text-xs text-destructive">{{ error }}</p>
      <div class="mt-5 flex justify-end gap-2">
        <button class="dialog-button" @click="emit('cancel')">{{ cancelLabel ?? '取消' }}</button>
        <button
          v-if="secondaryLabel"
          class="dialog-button"
          :class="secondaryDanger ? 'danger' : ''"
          @click="emit('secondary')"
        >
          {{ secondaryLabel }}
        </button>
        <button
          class="dialog-button"
          :class="danger ? 'danger' : 'primary'"
          @click="emit('confirm')"
        >
          {{ confirmLabel }}
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.dialog-button {
  display: inline-flex;
  align-items: center;
  gap: 0.35rem;
  border: 1px solid var(--border);
  border-radius: 0.375rem;
  padding: 0.3rem 0.55rem;
  font-size: 0.75rem;
  line-height: 1.1;
  white-space: nowrap;
  color: var(--foreground);
  background: transparent;
  transition: background-color 120ms ease;
}

.dialog-button:hover:not(:disabled) {
  background: var(--accent);
}

.dialog-button.primary {
  border-color: transparent;
  background: var(--primary);
  color: var(--primary-foreground);
}

.dialog-button.primary:hover:not(:disabled) {
  filter: brightness(1.08);
}

.dialog-button.danger {
  border-color: transparent;
  background: var(--destructive);
  color: white;
}

.dialog-button.danger:hover:not(:disabled) {
  filter: brightness(1.08);
}
</style>
