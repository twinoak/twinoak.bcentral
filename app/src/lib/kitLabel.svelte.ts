// The kit label (P4-10): what is printed on the A6 card that lives in the kit — the staff
// wifi and its passphrase, the box's address, the setup password, the two passwords, and the
// one operational rule ("the box must be online within 60 days", contract/sync-protocol.md
// "Box lifecycle"). The secrets are shown once: the wizard puts them here in memory as it
// generates them, the label page prints them, and a reload forgets them (nothing of this is
// stored anywhere in the browser). Settings → Box can print a label without the secrets it
// no longer knows; those fields read as blanks to fill in by hand.

export interface KitLabel {
  associationName: string;
  boxName: string;
  // "https://gvf.box.bcentral.dk".
  boxUrl: string;
  ssid: string;
  // null: not known here (not read back from the hub); printed as a blank.
  passphrase: string | null;
  setupPassword: string | null;
  staffPassword: string | null;
  adminPassword: string | null;
}

// The box must have been online within this many days, or its certificate is gone.
export const ONLINE_WITHIN_DAYS = 60;

let current: KitLabel | null = $state.raw(null);

export function kitLabel(): KitLabel | null {
  return current;
}

export function setKitLabel(label: KitLabel | null): void {
  current = label;
}

export function emptyKitLabel(): KitLabel {
  return {
    associationName: "",
    boxName: "",
    boxUrl: "",
    ssid: "",
    passphrase: null,
    setupPassword: null,
    staffPassword: null,
    adminPassword: null,
  };
}

// The label's lines in print order, each a key (box.label.<key>) and the value or null for
// a blank: the one rule the component and the test share.
export function labelLines(label: KitLabel): { key: string; value: string | null }[] {
  return [
    { key: "association", value: label.associationName || null },
    { key: "ssid", value: label.ssid || null },
    { key: "passphrase", value: label.passphrase },
    { key: "boxUrl", value: label.boxUrl || null },
    { key: "setupPassword", value: label.setupPassword },
    { key: "staffPassword", value: label.staffPassword },
    { key: "adminPassword", value: label.adminPassword },
  ];
}
