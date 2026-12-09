<script lang="ts">
  // The association's devices (P4-10, admin): every enrolled device with its name, role, who
  // vouched for it (an invitation's voucher, the setup wizard, the admin bootstrap, a pairing),
  // the hub it was enrolled on, when it was last seen here, its live sessions on this hub
  // (P5-03), revoked or not; Revoke per device
  // (sticky: its sessions end at once, the other hubs learn it in their next round). Under the
  // list the two password changes — staff and admin — each generated, shown once and applied
  // with POST /admin/password, which logs that role out everywhere on this hub (the admin's own
  // session with it). Enrolling is not done here: any staff device vouches with a code.
  import { t, language } from "../i18n/index.svelte.ts";
  import { generateSecret } from "../lib/generate.ts";
  import { showToast } from "../lib/toast.svelte.ts";
  import type { Device } from "../sync/boxTypes.ts";
  import { auth, boxErrorText, boxPortal, ownOrigin, sync } from "../sync/index.ts";
  import Icon from "./Icon.svelte";

  let devices: Device[] | null = $state(null);
  let error: string | null = $state(null);
  let busy = $state(false);
  let revoking: string | null = $state(null);
  // The password change under way: the role, the generated word, whether it is applied.
  let changing: "staff" | "admin" | null = $state(null);
  let newPassword = $state("");
  let changed = $state(false);

  const hubs = $derived(auth.announcedHubs());
  const myDeviceId = $derived(auth.me(sync.activeHub()?.origin ?? ownOrigin)?.deviceId ?? null);

  function hubName(hubId: string): string {
    return hubs.find((hub) => hub.hubId === hubId)?.name ?? hubId.slice(0, 8);
  }

  function deviceName(deviceId: string | undefined): string {
    if (deviceId === undefined) {
      return "";
    }
    return devices?.find((device) => device.deviceId === deviceId)?.name ?? deviceId.slice(0, 8);
  }

  function voucherText(device: Device): string {
    switch (device.enrolledBy.kind) {
      case "invitation":
        return t("box.devices.by.invitation", { name: deviceName(device.enrolledBy.deviceId) });
      case "setup":
        // The hub's own device row, made at its first start (no browser since P4-18).
        return t("box.devices.by.setup");
      case "admin":
        return t("box.devices.by.admin");
      default:
        return t("box.devices.by.pairing");
    }
  }

  function formatInstant(iso: string | undefined): string {
    if (iso === undefined) {
      return t("box.status.none");
    }
    return new Date(iso).toLocaleString(language(), { dateStyle: "short", timeStyle: "short" });
  }

  async function load() {
    error = null;
    try {
      devices = await boxPortal.listDevices();
    } catch (failure) {
      error = boxErrorText(failure);
    }
  }

  // The list is read once a hub answers (a direct load of the page comes before the first
  // round), and again on every `device` event (an enrolment, a revocation elsewhere).
  $effect(() => {
    boxPortal.listRevision();
    if (sync.activeClient() !== null) {
      void load();
    }
  });

  async function revoke(device: Device) {
    busy = true;
    error = null;
    try {
      const revoked = await boxPortal.revokeDevice(device.deviceId);
      devices = (devices ?? []).map((item) =>
        item.deviceId === revoked.deviceId ? revoked : item,
      );
      revoking = null;
      showToast(t("box.devices.revoked", { name: device.name }));
    } catch (failure) {
      error = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }

  function startChange(role: "staff" | "admin") {
    changing = role;
    newPassword = generateSecret();
    changed = false;
  }

  async function confirmChange() {
    if (changing === null) {
      return;
    }
    busy = true;
    error = null;
    try {
      await boxPortal.changePassword(changing, newPassword);
      changed = true;
      showToast(t("box.passwords.changed", { role: t(`box.passwords.role.${changing}`) }));
    } catch (failure) {
      error = boxErrorText(failure);
    } finally {
      busy = false;
    }
  }
</script>

<section class="card devices" aria-labelledby="box-devices-heading" data-box-devices>
  <h2 id="box-devices-heading" class="card-title">
    <span
      >{t("box.devices.title")}
      {#if devices !== null}<span class="count">{devices.length}</span>{/if}</span
    >
    <button type="button" class="btn btn-compact" disabled={busy} onclick={load}>
      <Icon name="retry" />{t("radio.contacts.refresh")}
    </button>
  </h2>
  <p class="msg">{t("box.devices.intro")}</p>
  {#if error !== null}
    <p class="msg msg-danger" role="alert"><Icon name="warning" />{error}</p>
  {/if}
  {#if devices !== null && devices.length === 0}
    <p class="msg">{t("box.devices.empty")}</p>
  {:else if devices !== null}
    <div class="table-box">
      <table class="table" data-devices-table>
        <thead>
          <tr>
            <th scope="col">{t("box.devices.column.name")}</th>
            <th scope="col">{t("box.devices.column.role")}</th>
            <th scope="col">{t("box.devices.column.vouchedBy")}</th>
            <th scope="col">{t("box.devices.column.hub")}</th>
            <th scope="col">{t("box.devices.column.lastSeen")}</th>
            <th scope="col" class="num wide-only">{t("box.devices.column.sessions")}</th>
            <th scope="col" class="wide-only">{t("box.devices.column.actions")}</th>
          </tr>
        </thead>
        <tbody>
          {#each devices as device (device.deviceId)}
            <tr data-device={device.deviceId} data-revoked={device.revoked}>
              <td class="label">
                {device.name}
                {#if device.deviceId === myDeviceId}
                  <span class="row-meta">· {t("box.devices.thisDevice")}</span>
                {/if}
                <!-- Below 1440 px the sessions sit under the name (P5-20). -->
                <span class="row-meta under" data-sessions-under
                  >{t("box.devices.sessionsUnder", {
                    n: device.sessions ?? t("box.status.none"),
                  })}</span
                >
              </td>
              <td>{t(`box.devices.role.${device.role}`)}</td>
              <td>{voucherText(device)}</td>
              <td>{hubName(device.enrolledOnHub)}</td>
              <td>{formatInstant(device.lastSeenAt)}</td>
              <td class="num wide-only" data-sessions={device.sessions}
                >{device.sessions ?? t("box.status.none")}</td
              >
              <td class="actions">
                {#if device.revoked}
                  <span class="chip chip-danger"
                    ><Icon name="close" />{t("box.devices.revokedAt", {
                      time: formatInstant(device.revokedAt),
                    })}</span
                  >
                {:else if revoking === device.deviceId}
                  <span class="confirm">
                    <button
                      type="button"
                      class="btn btn-compact btn-danger"
                      disabled={busy}
                      onclick={() => revoke(device)}
                    >
                      {t("box.devices.revokeConfirm")}
                    </button>
                    <button type="button" class="btn btn-compact" onclick={() => (revoking = null)}>
                      {t("journal.action.cancel")}
                    </button>
                  </span>
                {:else}
                  <button
                    type="button"
                    class="btn btn-compact"
                    disabled={busy}
                    onclick={() => (revoking = device.deviceId)}
                  >
                    {t("box.devices.revoke")}
                  </button>
                {/if}
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}

  <h3>{t("box.passwords.title")}</h3>
  <p class="msg">{t("box.passwords.intro")}</p>
  {#if changing === null}
    <div class="form-actions">
      <button
        type="button"
        class="btn"
        onclick={() => startChange("staff")}
        data-change-password="staff"
      >
        {t("box.passwords.changeStaff")}
      </button>
      <button
        type="button"
        class="btn"
        onclick={() => startChange("admin")}
        data-change-password="admin"
      >
        {t("box.passwords.changeAdmin")}
      </button>
    </div>
  {:else}
    <div class="field field-mono">
      <label for="new-password"
        >{t("box.passwords.new", { role: t(`box.passwords.role.${changing}`) })}</label
      >
      <div class="field-line">
        <input
          id="new-password"
          type="text"
          readonly
          value={newPassword}
          data-secret="newPassword"
        />
        {#if !changed}
          <button
            type="button"
            class="btn"
            disabled={busy}
            onclick={() => (newPassword = generateSecret())}
          >
            <Icon name="retry" />{t("box.wizard.generateAgain")}
          </button>
        {/if}
      </div>
      <span class="field-help"
        >{t(changed ? "box.passwords.changedHelp" : "box.passwords.newHelp")}</span
      >
    </div>
    <p class="msg msg-warn"><Icon name="warning" />{t("box.wizard.shownOnce")}</p>
    <div class="form-actions">
      {#if !changed}
        <button
          type="button"
          class="btn btn-primary"
          disabled={busy}
          onclick={confirmChange}
          data-change-confirm
        >
          {t("box.passwords.apply", { role: t(`box.passwords.role.${changing}`) })}
        </button>
      {/if}
      <button type="button" class="btn" disabled={busy} onclick={() => (changing = null)}>
        {t(changed ? "box.passwords.done" : "journal.action.cancel")}
      </button>
    </div>
  {/if}
</section>

<style>
  /* Layout only. */
  .devices {
    display: flex;
    flex-direction: column;
    gap: var(--s-3);
  }

  .devices .card-title {
    margin-bottom: 0;
  }

  .devices h3 {
    margin: var(--s-3) 0 0;
  }

  .msg {
    margin: 0;
  }

  .confirm {
    display: inline-flex;
    gap: var(--s-1);
  }

  .table-box {
    max-height: 20rem;
  }

  /* Tables that fit (P5-20): at 1440 px and up every column; below, the row is a grid of the
     five that remain, the sessions under the name and the actions on a line of their own under
     the row — inside the card, no sideways scroll. */
  .under {
    display: none;
  }

  @media (max-width: 89.99rem) {
    table[data-devices-table],
    table[data-devices-table] thead,
    table[data-devices-table] tbody {
      display: block;
    }

    table[data-devices-table] tr {
      display: grid;
      grid-template-columns:
        minmax(0, 1.2fr) minmax(0, 1fr) minmax(0, 1.5fr) minmax(0, 0.5fr)
        minmax(0, 1fr);
    }

    table[data-devices-table] .wide-only {
      display: none;
    }

    table[data-devices-table] .label {
      white-space: normal;
    }

    table[data-devices-table] td {
      overflow-wrap: anywhere;
    }

    table[data-devices-table] .under {
      display: block;
    }

    table[data-devices-table] tbody td:not(.actions) {
      border-bottom-width: 0;
    }

    table[data-devices-table] td.actions {
      grid-column: 1 / -1;
      padding-top: 0;
    }
  }

  .field {
    max-width: 32rem;
  }
</style>
