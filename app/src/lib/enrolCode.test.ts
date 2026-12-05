import { describe, expect, it } from "vitest";
import {
  clearBack,
  codeFrom,
  defaultDeviceName,
  emptyBoxes,
  fillBoxes,
  needsHomeScreenHint,
} from "./enrolCode.ts";

describe("the six boxes", () => {
  it("start empty and hold no code", () => {
    expect(emptyBoxes()).toEqual(["", "", "", "", "", ""]);
    expect(codeFrom(emptyBoxes())).toBeNull();
  });

  it("a typed digit fills its box and moves the cursor on; a letter is dropped", () => {
    const first = fillBoxes(emptyBoxes(), 0, "4");
    expect(first.boxes).toEqual(["4", "", "", "", "", ""]);
    expect(first.focus).toBe(1);
    const letter = fillBoxes(first.boxes, 1, "x");
    expect(letter.boxes).toEqual(["4", "", "", "", "", ""]);
    expect(letter.focus).toBe(1);
  });

  it("a paste of a 6-digit string into any box fills all six", () => {
    const pasted = fillBoxes(emptyBoxes(), 3, "483920");
    expect(pasted.boxes).toEqual(["4", "8", "3", "9", "2", "0"]);
    expect(pasted.focus).toBe(5);
    expect(codeFrom(pasted.boxes)).toBe("483920");
    // Spaces and dashes around the digits are ignored.
    expect(fillBoxes(emptyBoxes(), 0, " 483-920 ").boxes.join("")).toBe("483920");
  });

  it("a shorter paste fills from the box it landed in and stops at the end", () => {
    const partial = fillBoxes(emptyBoxes(), 4, "123");
    expect(partial.boxes).toEqual(["", "", "", "", "1", "2"]);
    expect(partial.focus).toBe(5);
    expect(codeFrom(partial.boxes)).toBeNull();
  });

  it("backspace clears the box, or steps back into the previous one", () => {
    const boxes = ["4", "8", "", "", "", ""];
    expect(clearBack(boxes, 1)).toEqual({ boxes: ["4", "", "", "", "", ""], focus: 1 });
    expect(clearBack(boxes, 2)).toEqual({ boxes: ["4", "", "", "", "", ""], focus: 1 });
    expect(clearBack(["", "", "", "", "", ""], 0).focus).toBe(0);
  });
});

describe("the device name", () => {
  const IPAD_SAFARI =
    "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.4 Safari/605.1.15";
  const EDGE_WINDOWS =
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 Edg/130.0.0.0";
  const CHROME_MAC =
    "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";

  it("names the browser and the system", () => {
    expect(defaultDeviceName(EDGE_WINDOWS)).toBe("Edge on Windows");
    expect(defaultDeviceName(CHROME_MAC)).toBe("Chrome on Mac");
    expect(defaultDeviceName(IPAD_SAFARI, 5)).toBe("Safari on iPad");
    expect(defaultDeviceName(IPAD_SAFARI, 0)).toBe("Safari on Mac");
    expect(defaultDeviceName("")).toBe("Browser");
  });

  it("the home-screen hint is for Safari on iPad and iPhone that is not installed", () => {
    expect(needsHomeScreenHint(IPAD_SAFARI, false, 5)).toBe(true);
    expect(needsHomeScreenHint(IPAD_SAFARI, true, 5)).toBe(false);
    expect(needsHomeScreenHint(EDGE_WINDOWS, false)).toBe(false);
    expect(
      needsHomeScreenHint("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X)", false),
    ).toBe(true);
  });
});
