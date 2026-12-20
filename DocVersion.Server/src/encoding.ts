export type TextEncoding =
  | "utf-8"
  | "utf-8-bom"
  | "utf-16le"
  | "utf-16be"
  | "windows-1252";

function detectEncoding(bytes: Uint8Array): TextEncoding {
  if (bytes[0] === 0xff && bytes[1] === 0xfe) return "utf-16le";
  if (bytes[0] === 0xfe && bytes[1] === 0xff) return "utf-16be";
  if (bytes[0] === 0xef && bytes[1] === 0xbb && bytes[2] === 0xbf)
    return "utf-8-bom";
  return "utf-8";
}

export function decodeText(bytes: Uint8Array): {
  text: string;
  encoding: TextEncoding;
} {
  const encoding = detectEncoding(bytes);
  const label = encoding === "utf-8-bom" ? "utf-8" : encoding;
  try {
    return {
      text: new TextDecoder(label, { fatal: true }).decode(bytes),
      encoding,
    };
  } catch {
    return {
      text: new TextDecoder("windows-1252").decode(bytes),
      encoding: "windows-1252",
    };
  }
}

function encodeUtf16(text: string, littleEndian: boolean) {
  const bytes = new Uint8Array(2 + text.length * 2);
  const view = new DataView(bytes.buffer);
  view.setUint16(0, 0xfeff, littleEndian);
  for (let i = 0; i < text.length; i++) {
    view.setUint16(2 + i * 2, text.charCodeAt(i), littleEndian);
  }
  return bytes;
}

function encodeWindows1252(text: string) {
  const allBytes = Uint8Array.from({ length: 256 }, (_, byte) => byte);
  const characters = new TextDecoder("windows-1252").decode(allBytes);
  const byteOf = new Map(Array.from(characters, (char, byte) => [char, byte]));

  const bytes = new Uint8Array(text.length);
  for (let i = 0; i < text.length; i++) {
    const byte = byteOf.get(text.charAt(i));
    if (byte === undefined) return null;
    bytes[i] = byte;
  }
  return bytes;
}

export function encodeText(text: string, encoding: TextEncoding) {
  switch (encoding) {
    case "utf-16le":
    case "utf-16be":
      return { bytes: encodeUtf16(text, encoding === "utf-16le"), encoding };
    case "windows-1252": {
      const bytes = encodeWindows1252(text);
      if (bytes) return { bytes, encoding };
      break;
    }
    case "utf-8-bom":
      return { bytes: new TextEncoder().encode(`\uFEFF${text}`), encoding };
  }
  return {
    bytes: new TextEncoder().encode(text),
    encoding: "utf-8" as TextEncoding,
  };
}
