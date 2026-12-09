// Hash routing by hand: ten screens, no library. "#/settings", "#/journal", "#/queue",
// "#/register", "#/register/print" (the register's print view, P1-06), "#/radio",
// "#/print" (the journal's print view, P1-04), "#/handover" (the shift handover, P1-08),
// "#/styleguide" (the design language's style guide, P2-01; not in the navigation), "#/portal"
// (the setup wizard, P4-10; the only screen in setup mode), "#/box" (Settings → Box), "#/box/status"
// (the box status page), "#/box/cards" (the printable kit and admin cards) and "#/board" (the projector
// view, P4-13; it alone may carry a query, `#/board?size=xl`) are routes; anything else —
// "#/", no hash, an unknown one — is the journal (P2-02: there is no
// home page; the journal is where the work is). "#/send" (P0-05's stand-in screen, absorbed
// into the journal screen in P0-07) opens the journal too, so an old bookmark still lands
// right. Later tasks add their screen to `Route`, `parseHash` and `hashFor`.

export type Route =
  | "settings"
  | "journal"
  | "queue"
  | "register"
  | "printRegister"
  | "radio"
  | "print"
  | "handover"
  | "styleguide"
  | "portal"
  | "box"
  | "boxStatus"
  | "cards"
  | "board";

const PRINT_REGISTER_HASH = "#/register/print";
// The box portal (P4-10): Settings → Box, the box status page, the two printable cards (P5-12).
const BOX_STATUS_HASH = "#/box/status";
const CARDS_HASH = "#/box/cards";
const BOARD_HASH = "#/board";

export function parseHash(hash: string): Route {
  if (hash === BOARD_HASH || hash.startsWith(`${BOARD_HASH}?`)) {
    return "board";
  }
  if (hash === "#/settings") {
    return "settings";
  }
  if (hash === "#/queue") {
    return "queue";
  }
  if (hash === "#/register") {
    return "register";
  }
  if (hash === PRINT_REGISTER_HASH) {
    return "printRegister";
  }
  if (hash === "#/radio") {
    return "radio";
  }
  if (hash === "#/print") {
    return "print";
  }
  if (hash === "#/handover") {
    return "handover";
  }
  if (hash === "#/styleguide") {
    return "styleguide";
  }
  if (hash === "#/portal") {
    return "portal";
  }
  if (hash === "#/box") {
    return "box";
  }
  if (hash === BOX_STATUS_HASH) {
    return "boxStatus";
  }
  if (hash === CARDS_HASH) {
    return "cards";
  }
  return "journal";
}

export function hashFor(route: Route): string {
  if (route === "printRegister") {
    return PRINT_REGISTER_HASH;
  }
  if (route === "boxStatus") {
    return BOX_STATUS_HASH;
  }
  if (route === "cards") {
    return CARDS_HASH;
  }
  if (route === "board") {
    return BOARD_HASH;
  }
  return `#/${route}`;
}

let current: Route = $state(typeof location === "undefined" ? "journal" : parseHash(location.hash));

if (typeof window !== "undefined") {
  window.addEventListener("hashchange", () => {
    current = parseHash(location.hash);
  });
}

export function route(): Route {
  return current;
}

export function navigate(to: Route): void {
  location.hash = hashFor(to);
}
