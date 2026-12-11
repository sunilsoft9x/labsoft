import AsyncStorage from '@react-native-async-storage/async-storage';
import type { AuditQueue } from '../lib/audit';

const key = (labId: string) => `labsoft.audit.v1.${labId}`;

/** The shelf-audit queue survives app restarts and lost connections until it is uploaded. */
export const auditStore = {
  async load(labId: string): Promise<AuditQueue | null> {
    const raw = await AsyncStorage.getItem(key(labId));
    if (!raw) return null;
    try {
      const queue = JSON.parse(raw) as AuditQueue;
      return queue.version === 1 && queue.labId === labId ? queue : null;
    } catch {
      return null;
    }
  },
  save: (queue: AuditQueue) => AsyncStorage.setItem(key(queue.labId), JSON.stringify(queue)),
  clear: (labId: string) => AsyncStorage.removeItem(key(labId)),
};
