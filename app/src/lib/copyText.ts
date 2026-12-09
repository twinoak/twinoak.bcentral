// Puts a text on the clipboard (P5-25: the TXT record on the setup wizard's last step). The
// wizard runs on http://192.168.4.1, where a browser has no `navigator.clipboard` (a secure
// context's alone); there the text is selected in a field of its own and copied with the older
// command, which any page may use while it handles the click. False when neither copied: the
// text is on the screen, to be selected by hand.
export async function copyText(text: string): Promise<boolean> {
  if (window.isSecureContext && navigator.clipboard !== undefined) {
    try {
      await navigator.clipboard.writeText(text);
      return true;
    } catch {
      // The older command below.
    }
  }
  const field = document.createElement("textarea");
  field.value = text;
  field.readOnly = true;
  field.style.position = "fixed";
  field.style.top = "0";
  field.style.opacity = "0";
  document.body.append(field);
  field.select();
  try {
    return document.execCommand("copy");
  } catch {
    return false;
  } finally {
    field.remove();
  }
}
