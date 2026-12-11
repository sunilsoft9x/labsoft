/**
 * The camera reports the same barcode many times a second. The gate lets a code
 * through once, then ignores that same code until it has been out of view for
 * `repeatMs`, so a deliberate second scan still works.
 */
export function createScanGate(repeatMs = 1500, now: () => number = Date.now) {
  let lastCode: string | null = null;
  let lastSeen = 0;
  return (code: string): boolean => {
    const t = now();
    const same = code === lastCode && t - lastSeen < repeatMs;
    lastCode = code;
    lastSeen = t;
    return !same;
  };
}
