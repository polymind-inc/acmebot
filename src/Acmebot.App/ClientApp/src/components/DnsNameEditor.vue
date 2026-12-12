<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { Check, Plus, Trash2 } from 'lucide-vue-next';

import type { SelectableDnsZone } from '@/api/types';
import { displayDnsName } from '@/utils/certificates';
import { createDelegatedCnameInstructions, createManagedDnsName, getNsDelegatedDnsNames, readDnsNameInput } from '@/utils/dnsNames';

const props = defineProps<{
  delegated: boolean;
  delegatedDnsAlias: string;
  selectedZone: SelectableDnsZone | null;
  dnsNames: string[];
  dnsProviderName: string;
}>();

const emit = defineEmits<{
  'add-dns-name': [dnsName: string, dnsProviderName: string];
  'remove-dns-name': [dnsName: string];
}>();

const recordName = ref('');
const dnsNameError = ref('');

const nsDnsNames = computed(() => props.delegated ? [] : getNsDelegatedDnsNames(props.selectedZone));
const otherDnsNames = computed(() => props.dnsNames.filter((name) => !nsDnsNames.value.includes(name.toLowerCase())));

const inputId = computed(() => props.delegated ? 'delegated-record-name' : 'managed-record-name');
const fullDnsName = computed(() => {
  if (props.delegated) {
    return recordName.value;
  }

  return props.selectedZone ? createManagedDnsName(recordName.value, props.selectedZone) : '';
});
const validation = computed(() => readDnsNameInput(fullDnsName.value, 'DNS Name'));
const preview = computed(() => props.delegated ? validation.value.value : fullDnsName.value);
const delegatedCnameInstructions = computed(() => createDelegatedCnameInstructions(props.dnsNames, props.delegatedDnsAlias));

watch(
  () => props.selectedZone,
  (zone, previousZone) => {
    dnsNameError.value = '';

    if (!props.delegated && (getNsDelegatedDnsNames(zone).length || getNsDelegatedDnsNames(previousZone).length)) {
      recordName.value = '';
    }
  },
);

function clearDnsNameError(): void {
  dnsNameError.value = '';
}

function hasNsName(name: string): boolean {
  return props.dnsNames.some((candidate) => candidate.toLowerCase() === name);
}

function toggleNsName(name: string): void {
  dnsNameError.value = '';

  if (!props.selectedZone || !nsDnsNames.value.includes(name)) {
    return;
  }

  const existingName = props.dnsNames.find((candidate) => candidate.toLowerCase() === name);

  if (existingName) {
    emit('remove-dns-name', existingName);
    return;
  }

  if (props.dnsProviderName && props.dnsProviderName !== props.selectedZone.dnsProviderName) {
    dnsNameError.value = 'DNS names in one certificate must use the same DNS provider.';
    return;
  }

  emit('add-dns-name', name, props.selectedZone.dnsProviderName);
}

function addDnsName(): void {
  dnsNameError.value = '';

  if (!props.selectedZone) {
    dnsNameError.value = props.delegated ? 'Select a DNS alias zone before adding a DNS name.' : 'Select a DNS zone before adding a DNS name.';
    return;
  }

  if (!props.delegated && props.dnsProviderName && props.dnsProviderName !== props.selectedZone.dnsProviderName) {
    dnsNameError.value = 'DNS names in one certificate must use the same DNS provider.';
    return;
  }

  const dnsNameValidation = validation.value;

  if (dnsNameValidation.message) {
    dnsNameError.value = dnsNameValidation.message;
    return;
  }

  if (props.dnsNames.some((dnsName) => dnsName.toLowerCase() === dnsNameValidation.value.toLowerCase())) {
    dnsNameError.value = 'This DNS name is already in the certificate.';
    return;
  }

  emit('add-dns-name', dnsNameValidation.value, props.selectedZone.dnsProviderName);
  recordName.value = '';
}
</script>

<template>
  <div class="form-section">
    <template v-if="nsDnsNames.length > 0">
      <span class="form-label">Certificate DNS names</span>
      <p class="inline-note">
        Select the parent domain, its wildcard, or both. Select a name again to remove it.
      </p>
      <div
        class="dns-list dns-list--editable"
        role="group"
        aria-label="Certificate name options"
      >
        <button
          v-for="name in nsDnsNames"
          :key="name"
          type="button"
          class="secondary-button ns-name-option"
          :class="{ 'is-selected': hasNsName(name) }"
          :aria-pressed="hasNsName(name)"
          @click="toggleNsName(name)"
        >
          <Check
            v-if="hasNsName(name)"
            :size="16"
            aria-hidden="true"
          />
          <Plus
            v-else
            :size="16"
            aria-hidden="true"
          />
          {{ displayDnsName(name) }}
        </button>
      </div>
      <div class="form-result ns-validation-details">
        <div class="ns-validation-details__item">
          <span>Azure DNS validation zone</span>
          <strong>{{ selectedZone ? displayDnsName(selectedZone.name) : '' }}</strong>
        </div>
        <div class="ns-validation-details__item">
          <span>TXT record</span>
          <strong>@ (zone apex)</strong>
        </div>
      </div>
      <p class="inline-note">
        The parent domain must delegate this challenge zone through NS records.
        Acmebot preserves existing Azure DNS apex TXT values during validation.
      </p>
    </template>
    <template v-else>
      <label
        class="form-label"
        :for="inputId"
      >DNS Name</label>
      <div
        class="compound-input"
        :class="{ 'compound-input--plain': delegated }"
      >
        <input
          :id="inputId"
          v-model="recordName"
          type="text"
          :placeholder="delegated ? 'www.example.com, *.example.com' : '@, www, api, *'"
          :disabled="!selectedZone"
          :aria-invalid="dnsNameError ? 'true' : 'false'"
          @keydown.enter.prevent="addDnsName"
          @input="clearDnsNameError"
        >
        <span
          v-if="!delegated"
          class="compound-input__suffix"
        >.{{ selectedZone ? displayDnsName(selectedZone.name) : 'zone' }}</span>
        <button
          class="icon-button"
          type="button"
          :disabled="!selectedZone"
          @click="addDnsName"
        >
          <Plus
            :size="16"
            aria-hidden="true"
          />
          <span>Add</span>
        </button>
      </div>
      <div
        v-if="preview"
        class="form-result"
      >
        <span>{{ delegated ? 'Requested DNS name' : 'Full DNS name' }}</span>
        <strong>{{ displayDnsName(preview) }}</strong>
      </div>
    </template>
    <p
      v-if="dnsNameError"
      class="form-error"
    >
      {{ dnsNameError }}
    </p>
    <div class="dns-list dns-list--editable">
      <span
        v-for="dnsName in otherDnsNames"
        :key="dnsName"
        class="dns-chip dns-chip--removable"
      >
        {{ displayDnsName(dnsName) }}
        <button
          type="button"
          title="Remove DNS name"
          @click="emit('remove-dns-name', dnsName)"
        >
          <Trash2
            :size="13"
            aria-hidden="true"
          />
        </button>
      </span>
    </div>
    <div
      v-if="delegatedDnsAlias"
      class="delegated-alias"
    >
      <div class="form-result">
        <span>DNS alias</span>
        <strong>{{ displayDnsName(delegatedDnsAlias) }}</strong>
      </div>
      <div class="cname-list">
        <div
          v-for="instruction in delegatedCnameInstructions"
          :key="instruction.source"
          class="cname-row"
        >
          <span>{{ displayDnsName(instruction.source) }}</span>
          <strong>{{ displayDnsName(instruction.target) }}</strong>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.ns-name-option {
  max-width: 100%;
  white-space: normal;
  overflow-wrap: anywhere;
}

.ns-name-option.is-selected {
  border-color: #c7e0f4;
  background: var(--color-accent-soft);
  color: #124b78;
}

.ns-name-option:focus-visible {
  outline: 2px solid var(--color-accent);
  outline-offset: 2px;
}

.ns-validation-details {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  gap: 16px;
}

.ns-validation-details__item {
  min-width: 0;
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 4px;
}
</style>
