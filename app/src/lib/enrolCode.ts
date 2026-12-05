// The enrol card's rules (P4-06, docs/security.md "vouching"): six boxes for the six digits of
// an invitation code, a paste that fills them, the code they hold, and the device name the
// card starts with. Pure, so the card is tested without a browser.

export const CODE_LENGTH = 6;

export type CodeBoxes = readonly string[];

export function emptyBoxes(): string[] {
  return Array.from({ length: CODE_LENGTH }, () => "");
}

// What typing or pasting `text` into box `index` leaves in the boxes: the digits of the text,
// one per box from `index` on, anything else dropped; a six-digit paste into any box fills
// all six. Returns the boxes and the box the cursor should move to.
export function fillBoxes(
  boxes: CodeBoxes,
  index: number,
  text: string,
): { boxes: string[]; focus: number } {
  const digits = text.replace(/\D/g, "");
  const next = [...boxes];
  if (digits.length === 0) {
    next[index] = "";
    return { boxes: next, focus: index };
  }
  const start = digits.length >= CODE_LENGTH ? 0 : index;
  let position = start;
  for (const digit of digits) {
    if (position >= CODE_LENGTH) {
      break;
    }
    next[position] = digit;
    position += 1;
  }
  return { boxes: next, focus: Math.min(position, CODE_LENGTH - 1) };
}

// Backspace in an empty box moves to the one before and clears it.
export function clearBack(boxes: CodeBoxes, index: number): { boxes: string[]; focus: number } {
  const next = [...boxes];
  if (next[index] !== "") {
    next[index] = "";
    return { boxes: next, focus: index };
  }
  const previous = Math.max(0, index - 1);
  next[previous] = "";
  return { boxes: next, focus: previous };
}

// The six digits as the code, or null while a box is empty.
export function codeFrom(boxes: CodeBoxes): string | null {
  const code = boxes.join("");
  return /^[0-9]{6}$/.test(code) ? code : null;
}

// The name the device-name field starts with: the browser and the system, as the hub's device
// list will show it ("Safari on iPad", "Chrome on Windows"). `touchPoints` tells an iPad from a
// Mac: iPadOS Safari calls itself a Macintosh.
export function defaultDeviceName(userAgent: string, touchPoints = 0): string {
  const ua = userAgent;
  let browser = "Browser";
  if (/Edg\//.test(ua)) {
    browser = "Edge";
  } else if (/Chrome\//.test(ua) && !/Chromium/.test(ua)) {
    browser = "Chrome";
  } else if (/Firefox\//.test(ua)) {
    browser = "Firefox";
  } else if (/Safari\//.test(ua) && /Version\//.test(ua)) {
    browser = "Safari";
  }
  let system = "";
  if (/iPad/.test(ua) || (/Macintosh/.test(ua) && touchPoints > 1)) {
    system = "iPad";
  } else if (/iPhone/.test(ua)) {
    system = "iPhone";
  } else if (/Android/.test(ua)) {
    system = "Android";
  } else if (/Windows/.test(ua)) {
    system = "Windows";
  } else if (/Macintosh|Mac OS X/.test(ua)) {
    system = "Mac";
  } else if (/CrOS/.test(ua)) {
    system = "Chromebook";
  } else if (/Linux/.test(ua)) {
    system = "Linux";
  }
  return system === "" ? browser : `${browser} on ${system}`;
}

// Whether the browser is Safari on an iPad or iPhone that is not installed to the home
// screen: the enrol card then says to add it, since Safari deletes a site's storage — the key
// with it — after 7 days without use.
export function needsHomeScreenHint(
  userAgent: string,
  standalone: boolean,
  touchPoints = 0,
): boolean {
  if (standalone) {
    return false;
  }
  return /iPad|iPhone/.test(userAgent) || (/Macintosh/.test(userAgent) && touchPoints > 1);
}
