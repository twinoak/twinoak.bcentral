// The two printed cards (P5-12; they replace the one kit label of P4-10). What used to be one
// A6 card in the kit carried everything, so whoever found the kit had the admin password and
// the way to reset the box. Now:
//
//   the kit card    lives in the kit, for the staff: the association, the staff wifi and its
//                   passphrase (and the wifi as a QR code), the box's address, the staff
//                   password, and the rules: the box online within 60 days, a device back
//                   within 60 days, how to let someone in, a replaced box is factory-reset;
//   the admin card  is kept apart from the kit, by the admin: the admin password, the setup
//                   passphrase (the setup wifi and the setup login after a reset), the backup
//                   key — as a QR code and as text — without which no backup opens, and the
//                   takeover steps.
//
// Both are dated, so an old card is told from the current one. The secrets are shown once: the
// wizard puts them here in memory as it generates them, the cards page prints them, and a
// reload forgets them (nothing of this is stored anywhere in the browser). Settings → Box can
// print cards without the secrets it no longer knows; those fields read as blanks to fill in
// by hand.

export interface Cards {
  associationName: string;
  boxName: string;
  // "https://gvf.box.bcentral.dk".
  boxUrl: string;
  ssid: string;
  // null: not known here (not read back from the hub); printed as a blank.
  passphrase: string | null;
  staffPassword: string | null;
  setupPassword: string | null;
  adminPassword: string | null;
  // AGE-SECRET-KEY-1…: the private half of the backup key (lib/backupKey.ts).
  backupKey: string | null;
  // The day the cards were made, YYYY-MM-DD.
  printedOn: string;
}

// The box must have been online within this many days, or its certificate is gone.
export const ONLINE_WITHIN_DAYS = 60;

export type CardKind = "kit" | "admin";

export interface CardLine {
  // box.cards.<key>
  key: string;
  // null: a blank to fill in by hand.
  value: string | null;
}

let current: Cards | null = $state.raw(null);

export function cards(): Cards | null {
  return current;
}

export function setCards(next: Cards | null): void {
  current = next;
}

// The local calendar day of `now` (ms), as the cards carry it.
export function cardDate(now: number): string {
  const date = new Date(now);
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${String(date.getFullYear())}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

export function emptyCards(printedOn: string): Cards {
  return {
    associationName: "",
    boxName: "",
    boxUrl: "",
    ssid: "",
    passphrase: null,
    staffPassword: null,
    setupPassword: null,
    adminPassword: null,
    backupKey: null,
    printedOn,
  };
}

// The kit card's lines in print order. Nothing of the admin's is on it: not the admin password,
// not the setup passphrase, not the backup key (lib/cards.test.ts holds that).
export function kitCardLines(card: Cards): CardLine[] {
  return [
    { key: "association", value: card.associationName || null },
    { key: "ssid", value: card.ssid || null },
    { key: "passphrase", value: card.passphrase },
    { key: "boxUrl", value: card.boxUrl || null },
    { key: "staffPassword", value: card.staffPassword },
  ];
}

// The admin card's lines; the backup key is the last one and is also drawn as a QR code.
export function adminCardLines(card: Cards): CardLine[] {
  return [
    { key: "association", value: card.associationName || null },
    { key: "boxUrl", value: card.boxUrl || null },
    { key: "adminPassword", value: card.adminPassword },
    { key: "setupPassword", value: card.setupPassword },
    { key: "backupKey", value: card.backupKey },
  ];
}

// The staff wifi as the QR code a phone's or tablet's camera joins from (the de-facto
// `WIFI:` format): backslash, semicolon, comma, colon and the double quote are escaped. Null
// while the passphrase is not known here.
export function wifiQrText(card: Cards): string | null {
  if (card.ssid === "" || card.passphrase === null) {
    return null;
  }
  const escape = (text: string) => text.replace(/([\\;,:"])/g, "\\$1");
  return `WIFI:T:WPA;S:${escape(card.ssid)};P:${escape(card.passphrase)};;`;
}

// The sentences under each card's lines (box.cards.<kind>.<key>), in print order. The kit
// card: the box online within 60 days, an enrolled device back within 60 days, how a new
// device is let in, and what happens to a box that was replaced. The admin card: keep it
// apart, the takeover from the backup stick step by step, and the setup wifi after a reset.
export const CARD_RULES: Record<CardKind, readonly string[]> = {
  kit: ["onlineWithin", "devices", "letIn", "replaced"],
  admin: ["keepApart", "takeover", "setupHelp"],
};

export function cardLines(kind: CardKind, card: Cards): CardLine[] {
  return kind === "kit" ? kitCardLines(card) : adminCardLines(card);
}
