<script setup lang="ts">
import { computed, nextTick, ref, shallowRef } from 'vue';
import { KeyRound, Pencil } from 'lucide-vue-next';

import { ecKeyCurves, rsaKeySizes, type CertificateItem, type CertificateKeyPolicy } from '@/api/types';
import { canEditKeyPolicy, formatActiveKey, formatKeyNote, formatKeyPolicy, getCurveWarning, isDeprecatedCurve, matchesKeyPolicy } from '@/utils/certificates';

const props = defineProps<{ certificate: CertificateItem; busy: boolean }>();
const emit = defineEmits<{ save: [policy: CertificateKeyPolicy] }>();

const hsm = props.certificate.keyType?.endsWith('-HSM');
const options = [
  ...rsaKeySizes.map<CertificateKeyPolicy>((keySize) => ({ keyType: hsm ? 'RSA-HSM' : 'RSA', keySize })),
  ...ecKeyCurves.map<CertificateKeyPolicy>((keyCurveName) => ({ keyType: hsm ? 'EC-HSM' : 'EC', keyCurveName })),
];
const current = options.find((option) => matchesKeyPolicy(props.certificate, option));
const selected = shallowRef(current);
const warning = computed(() => getCurveWarning(props.certificate));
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
        <span>Key</span>
        <strong>{{ formatActiveKey(certificate) }}</strong>
        <span v-if="formatKeyNote(certificate)">{{ formatKeyNote(certificate) }}</span>
        <small
          v-if="warning"
          class="curve-warning"
        >{{ warning }}</small>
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
        <small
          v-if="isDeprecatedCurve(selected?.keyCurveName)"
          class="curve-warning"
          role="status"
        >{{ selected?.keyCurveName }} is deprecated. Choose P-384 for the next renewal.</small>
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

.key-policy > small {
  flex: 1 1 180px;
  color: var(--color-muted);
  font-size: 0.8rem;
}
</style>
