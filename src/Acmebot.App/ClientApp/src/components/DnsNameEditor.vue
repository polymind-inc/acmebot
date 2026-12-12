<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { Plus, Trash2 } from 'lucide-vue-next';

import type { SelectableDnsZone } from '@/api/types';
import { displayDnsName } from '@/utils/certificates';
import { createDelegatedCnameInstructions, createManagedDnsName, readDnsNameInput } from '@/utils/dnsNames';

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
  () => {
    dnsNameError.value = '';
  },
);

function clearDnsNameError(): void {
  dnsNameError.value = '';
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
    <p
      v-if="dnsNameError"
      class="form-error"
    >
      {{ dnsNameError }}
    </p>
    <div class="dns-list dns-list--editable">
      <span
        v-for="dnsName in dnsNames"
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
