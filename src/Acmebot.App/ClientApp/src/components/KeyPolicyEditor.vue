<script setup lang="ts">
import { nextTick, ref, shallowRef } from 'vue';
import { KeyRound, Pencil } from 'lucide-vue-next';

import type { CertificateItem, CertificateKeyPolicy, KeyCurveName } from '@/api/types';
import { canEditKeyPolicy, formatKeyPolicy } from '@/utils/certificates';

const props = defineProps<{ certificate: CertificateItem; busy: boolean }>();
const emit = defineEmits<{ save: [policy: CertificateKeyPolicy] }>();

const hsm = props.certificate.keyType?.endsWith('-HSM');
const curves: KeyCurveName[] = ['P-256', 'P-384', 'P-521', 'P-256K'];
const options = [
  ...[2048, 3072, 4096].map<CertificateKeyPolicy>((keySize) => ({ keyType: hsm ? 'RSA-HSM' : 'RSA', keySize })),
  ...curves.map<CertificateKeyPolicy>((keyCurveName) => ({ keyType: hsm ? 'EC-HSM' : 'EC', keyCurveName })),
];
const current = options.find((option) => option.keyType === props.certificate.keyType &&
  (option.keySize ?? option.keyCurveName) === (props.certificate.keySize ?? props.certificate.keyCurveName));
const selected = shallowRef(current);
const editing = ref(false);
const editButton = ref<HTMLButtonElement>();
const select = ref<HTMLSelectElement>();

async function setEditing(value: boolean): Promise<void> {
  selected.value = current;
  editing.value = value;
  await nextTick();
  (value ? select : editButton).value?.focus();
}
</script>

<template>
  <div class="detail-item">
    <KeyRound
      :size="17"
      aria-hidden="true"
    />
    <template v-if="!editing || !canEditKeyPolicy(certificate)">
      <div class="detail-item__body">
        <span>Key policy</span>
        <strong>{{ formatKeyPolicy(certificate) }}</strong>
      </div>
      <button
        v-if="canEditKeyPolicy(certificate)"
        ref="editButton"
        class="icon-only-button"
        type="button"
        title="Edit key policy"
        aria-label="Edit key policy"
        :disabled="busy"
        @click="setEditing(true)"
      >
        <Pencil
          :size="15"
          aria-hidden="true"
        />
      </button>
    </template>
    <form
      v-else
      class="detail-item__body key-policy"
      @keydown.esc.stop.prevent="!busy && setEditing(false)"
      @submit.prevent="selected && emit('save', selected)"
    >
      <label class="form-field">
        <span class="form-label">Key policy</span>
        <select
          ref="select"
          v-model="selected"
          :disabled="busy"
          required
        >
          <option
            v-for="option in options"
            :key="option.keySize ?? option.keyCurveName"
            :value="option"
          >
            {{ formatKeyPolicy(option) }}
          </option>
        </select>
      </label>
      <small>Applies at the next renewal.</small>
      <button
        class="secondary-button"
        type="button"
        :disabled="busy"
        @click="setEditing(false)"
      >
        Cancel
      </button>
      <button
        class="primary-button"
        type="submit"
        :disabled="busy || !selected || selected === current"
      >
        Save
      </button>
    </form>
  </div>
</template>

<style scoped>
.key-policy {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: flex-end;
  gap: 8px;
}

.key-policy .form-field {
  flex: 1 1 100%;
}

.key-policy select {
  font-size: 0.86rem;
  font-weight: 700;
}

.key-policy small {
  flex: 1 1 180px;
  color: var(--color-muted);
  font-size: 0.8rem;
}
</style>
