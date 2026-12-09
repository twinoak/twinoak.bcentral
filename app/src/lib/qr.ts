// A QR code as one SVG path (P5-12: the backup key on the admin card). The modules come from
// `qrcode-generator`; the path is built here so the card is plain SVG that prints sharp at any
// size, with no canvas and no image.

import qrcode from "qrcode-generator";

export interface QrCode {
  // Modules per side, without the quiet zone.
  size: number;
  // One closed 1×1 square per dark module, in module units from the top left.
  path: string;
}

// Error correction M: a card that has been in a pocket still reads. The type number is chosen
// by the library for the text's length.
export function qrCode(text: string): QrCode {
  const code = qrcode(0, "M");
  code.addData(text);
  code.make();
  const size = code.getModuleCount();
  const squares: string[] = [];
  for (let row = 0; row < size; row += 1) {
    for (let column = 0; column < size; column += 1) {
      if (code.isDark(row, column)) {
        squares.push(`M${String(column)} ${String(row)}h1v1h-1z`);
      }
    }
  }
  return { size, path: squares.join("") };
}
