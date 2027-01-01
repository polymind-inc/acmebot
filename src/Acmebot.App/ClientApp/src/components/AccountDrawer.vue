<script setup lang="ts">
import { AlertTriangle, ChevronDown, Copy, Info, KeyRound, LoaderCircle, RefreshCw, X } from 'lucide-vue-next';

import type { AccountInfo } from '@/api/types';
import { getRolloverAction } from '@/utils/account';

defineProps<{
  account: AccountInfo | null;
  open: boolean;
  loading: boolean;
  error: string;
}>();

const emit = defineEmits<{
  close: [];
  copy: [label: string, value: string];
  retry: [];
  rollover: [];
}>();
</script>

<template>
  <Teleport to="body">
    <div
      v-if="open"
      class="drawer-shell"
      role="dialog"
      aria-modal="true"
      aria-labelledby="account-details-heading"
    >
      <button
        class="drawer-scrim"
        type="button"
        title="Close account information"
        aria-label="Close account information"
        @click="emit('close')"
      />
      <aside class="drawer">
        <header class="drawer__header">
          <div>
            <div class="eyebrow">
              ACME
            </div>
            <h2 id="account-details-heading">
              Account information
            </h2>
          </div>
          <button
            class="icon-only-button"
            type="button"
            title="Close account information"
            aria-label="Close account information"
            @click="emit('close')"
          >
            <X
              :size="18"
              aria-hidden="true"
            />
          </button>
        </header>

        <section
          v-if="loading && !account"
          class="drawer-state"
          role="status"
        >
          <LoaderCircle
            class="spin"
            :size="24"
            aria-hidden="true"
          />
          <div>
            <strong>Loading account information</strong>
            <p>The ACME account is being prepared.</p>
          </div>
        </section>

        <section
          v-else-if="error && !account"
          class="drawer-state drawer-state--error"
          role="alert"
        >
          <AlertTriangle
            :size="24"
            aria-hidden="true"
          />
          <div>
            <strong>Failed to load account information</strong>
            <p>{{ error }}</p>
            <button
              class="secondary-button"
              type="button"
              @click="emit('retry')"
            >
              <RefreshCw
                :size="16"
                aria-hidden="true"
              />
              Retry
            </button>
          </div>
        </section>

        <template v-else-if="account">
          <section class="detail-section signing-key">
            <div
              class="key-heading"
              role="status"
            >
              <KeyRound
                :size="18"
                aria-hidden="true"
              />
              <div>
                <h3>Signing key</h3>
                <div class="key-value">
                  {{ account.signingAlgorithm ?? 'Unknown' }}
                  <template v-if="account.signingAlgorithm === 'ES256'">
                    (P-256)
                  </template>
                  <template v-else-if="account.signingAlgorithm === 'ES384'">
                    (P-384)
                  </template>
                </div>
              </div>
              <span
                v-if="account.signingAlgorithm === 'ES256'"
                class="metadata-chip metadata-chip--warning"
              >
                <AlertTriangle
                  :size="13"
                  aria-hidden="true"
                />
                Deprecated
              </span>
            </div>
            <template v-if="account.signingAlgorithm !== 'ES384'">
              <p
                v-if="account.rolloverPending && !account.canRollover"
                class="account-drawer__note"
              >
                Rollover is incomplete. Ask an administrator with the Acmebot.ManageAccount role to resume it.
              </p>
              <p
                v-else-if="!account.rolloverPending && account.keyChangeSupported === false"
                class="account-drawer__note"
              >
                This CA does not advertise keyChange. Contact the CA about switching to P-384.
              </p>
              <p
                v-else-if="!account.rolloverPending && !account.keyChangeSupported"
                class="account-drawer__note"
              >
                This server does not report whether the account key can be changed.
              </p>
              <p
                v-else-if="!getRolloverAction(account)"
                class="account-drawer__note"
              >
                Ask an administrator with the Acmebot.ManageAccount role to switch to P-384.
              </p>
              <details
                v-else
                class="rollover"
              >
                <summary>
                  {{ account.rolloverPending ? 'Resume key rollover' : 'Switch to P-384' }}
                  <ChevronDown
                    :size="16"
                    aria-hidden="true"
                  />
                </summary>
                <div class="rollover-review">
                  <p v-if="account.rolloverPending">
                    Acmebot will check whether the CA accepted the saved key and finish the switch if possible.
                    Keep all account files until recovery completes.
                  </p>
                  <p v-else>
                    All workers will use <strong>ES384 (P-384)</strong> to sign ACME requests.
                    Your account URL and certificate keys will stay the same.
                  </p>
                  <ul>
                    <li>Wait for active orders to finish.</li>
                    <li>Review any DNS-PERSIST-01 bindings with your CA.</li>
                  </ul>
                  <button
                    class="primary-button"
                    type="button"
                    :disabled="loading"
                    @click="emit('rollover')"
                  >
                    <LoaderCircle
                      v-if="loading"
                      class="spin"
                      :size="16"
                      aria-hidden="true"
                    />
                    {{ loading ? 'Updating key…' : account.rolloverPending ? 'Confirm recovery' : 'Confirm switch to P-384' }}
                  </button>
                </div>
              </details>
            </template>
            <p
              v-if="error"
              role="alert"
              class="rollover-error"
            >
              {{ error }}
            </p>
          </section>

          <section class="detail-section">
            <h3>Directory URL</h3>
            <div class="account-identity-list">
              <div class="account-identity-row">
                <span class="metadata-value metadata-value--mono">{{ account.directoryUrl }}</span>
                <button
                  class="copy-button"
                  type="button"
                  title="Copy directory URL"
                  aria-label="Copy directory URL"
                  @click="emit('copy', 'Directory URL', account.directoryUrl)"
                >
                  <Copy
                    :size="15"
                    aria-hidden="true"
                  />
                </button>
              </div>
            </div>
          </section>

          <section class="detail-section">
            <h3>CAA identities</h3>
            <div
              v-if="account.caaIdentities.length === 0"
              class="drawer-empty"
            >
              <Info
                :size="20"
                aria-hidden="true"
              />
              <div>
                <strong>No CAA identities advertised</strong>
                <p>The ACME directory did not provide any CAA identities.</p>
              </div>
            </div>
            <ul
              v-else
              class="account-identity-list"
            >
              <li
                v-for="(identity, index) in account.caaIdentities"
                :key="`${identity}-${index}`"
                class="account-identity-row"
              >
                <span class="metadata-value metadata-value--mono">{{ identity }}</span>
                <button
                  class="copy-button"
                  type="button"
                  :title="`Copy CAA identity ${identity}`"
                  :aria-label="`Copy CAA identity ${identity}`"
                  @click="emit('copy', 'CAA identity', identity)"
                >
                  <Copy
                    :size="15"
                    aria-hidden="true"
                  />
                </button>
              </li>
            </ul>
          </section>

          <details class="detail-section dns-details">
            <summary>
              DNS-PERSIST-01
              <ChevronDown
                :size="16"
                aria-hidden="true"
              />
            </summary>
            <dl class="metadata-list">
              <div class="metadata-row metadata-row--stacked">
                <dt>CA pre-provisioning metadata</dt>
                <dd>{{ account.dnsPersist01 ? (account.dnsPersist01.preProvisioningMetadataAvailable ? 'Available' : 'Not available') : 'Unknown (server did not report metadata)' }}</dd>
              </div>
              <template v-if="account.dnsPersist01">
                <div class="metadata-row metadata-row--stacked">
                  <dt>Issuer domain names</dt>
                  <dd class="metadata-value metadata-value--mono">
                    {{ account.dnsPersist01.issuerDomainNames.join(', ') || 'None advertised' }}
                  </dd>
                </div>
                <div class="metadata-row metadata-row--stacked">
                  <dt>Account hash prefix</dt>
                  <dd class="metadata-value metadata-value--mono">
                    {{ account.dnsPersist01.accountHashPrefix ?? 'None advertised' }}
                  </dd>
                </div>
              </template>
            </dl>
            <p class="account-drawer__note">
              Acmebot does not support DNS-PERSIST-01 issuance or record generation yet. Keep DNS-01 provider permissions in place.
            </p>
          </details>
        </template>

        <footer class="drawer__footer">
          <button
            class="secondary-button"
            type="button"
            @click="emit('close')"
          >
            Close
          </button>
        </footer>
      </aside>
    </div>
  </Teleport>
</template>

<style scoped>
.key-heading {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 10px;
}

.key-heading > svg {
  color: var(--color-accent);
}

.key-heading .metadata-chip {
  margin-left: auto;
  gap: 5px;
}

.key-value {
  margin-top: 4px;
  font-size: 0.86rem;
}

.signing-key p,
.rollover-review {
  font-size: 0.86rem;
  line-height: 1.5;
}

.signing-key > p,
.dns-details p {
  margin: 10px 0 0;
}

.rollover-error {
  color: var(--color-danger);
  overflow-wrap: anywhere;
}

summary {
  display: flex;
  align-items: center;
  justify-content: space-between;
  cursor: pointer;
  list-style: none;
  font-size: 0.92rem;
  font-weight: 700;
}

summary::-webkit-details-marker {
  display: none;
}

details[open] > summary svg {
  transform: rotate(180deg);
}

.rollover {
  margin-top: 14px;
  border: 1px solid var(--color-border);
  border-radius: var(--radius-sm);
}

.rollover summary {
  padding: 11px 12px;
  color: var(--color-accent);
  font-size: 0.86rem;
  font-weight: 600;
  border-radius: inherit;
}

.rollover summary:hover,
.rollover[open] summary {
  background: var(--color-accent-soft);
}

.rollover-review {
  padding: 14px;
}

.rollover-review p {
  margin: 0;
}

.rollover-review ul {
  padding-left: 18px;
  margin: 8px 0 16px;
  color: var(--color-muted);
}
</style>
