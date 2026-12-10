import { useEffect, useState } from 'react';
import { Alert, Pressable, Text, View } from 'react-native';
import { ApiError } from '../src/api/types';
import { Scanner } from '../src/components/Scanner';
import { Banner, Button, Card, colors, Field, Muted, OfflineBanner, Screen, Title } from '../src/components/ui';
import { AuditQueue, AuditUploadError, buildStocktakeDraft, isEmpty, newAudit, removeCode, scanIntoAudit, setCount } from '../src/lib/audit';
import { newIdempotencyKey } from '../src/lib/ids';
import { can, canMutate, PERMS } from '../src/lib/rules';
import { auditStore } from '../src/state/auditStore';
import { useItems } from '../src/state/labQueries';
import { useSession } from '../src/state/session';

export default function ShelfAudit() {
  const { api, me, lab, online } = useSession();
  const items = useItems();
  const [queue, setQueue] = useState<AuditQueue | null>(null);
  const [message, setMessage] = useState<{ tone: 'info' | 'error' | 'ok' | 'warn'; text: string } | null>(null);
  const [uploading, setUploading] = useState(false);

  useEffect(() => {
    if (!lab) return;
    void auditStore.load(lab.id).then((saved) => setQueue(saved ?? newAudit(lab.id, newIdempotencyKey(), new Date())));
  }, [lab]);

  if (!lab || !can(me, lab, PERMS.audit)) {
    return (
      <Screen>
        <Banner tone="error">You cannot run stocktakes in this lab.</Banner>
      </Screen>
    );
  }
  if (!queue) return <Screen><Muted>Loading…</Muted></Screen>;

  const update = (next: AuditQueue) => {
    setQueue(next);
    void auditStore.save(next);
  };

  const nameFor = (code: string) => {
    const sku = code.slice(6);
    return items.data?.find((item) => item.sku === sku)?.name ?? sku;
  };
  const isSerialised = (code: string) => items.data?.find((item) => item.sku === code.slice(6))?.tracking === 'Serialised';

  const upload = async () => {
    setUploading(true);
    setMessage(null);
    try {
      const body = await buildStocktakeDraft(queue, (code) => api.scan(lab.id, code));
      const draft = await api.createStocktakeDraft(lab.id, body, queue.idempotencyKey);
      await auditStore.clear(lab.id);
      setQueue(newAudit(lab.id, newIdempotencyKey(), new Date()));
      setMessage({ tone: 'ok', text: `Uploaded as draft stocktake (${draft.lines.length} lines). An Incharge reviews and applies it on the web.` });
    } catch (err) {
      if (err instanceof AuditUploadError) setMessage({ tone: 'error', text: err.problems.join('\n') });
      else if (err instanceof ApiError && err.status < 500) {
        // The server refused this body; after the user fixes the counts it is a new upload.
        update({ ...queue, idempotencyKey: newIdempotencyKey() });
        setMessage({ tone: 'error', text: err.message });
      } else setMessage({ tone: 'error', text: `Upload failed, counts are kept: ${(err as Error).message}` });
    } finally {
      setUploading(false);
    }
  };

  const discard = () =>
    Alert.alert('Discard this audit?', 'All counts on this phone are removed.', [
      { text: 'Keep', style: 'cancel' },
      {
        text: 'Discard',
        style: 'destructive',
        onPress: () => {
          void auditStore.clear(lab.id);
          setQueue(newAudit(lab.id, newIdempotencyKey(), new Date()));
        },
      },
    ]);

  return (
    <Screen>
      <OfflineBanner online={online} />
      <Muted>Works offline. Scan the shelf label, then each item label (and enter the count) and every unit label. Counts stay on the phone until you upload.</Muted>
      <Scanner
        height={220}
        onScan={(code) => {
          const result = scanIntoAudit(queue, code);
          update(result.queue);
          setMessage({ tone: result.message === 'Not a LabSoft label' ? 'warn' : 'info', text: result.message });
        }}
      />
      {message ? <Banner tone={message.tone}>{message.text}</Banner> : null}
      <Card>
        <Title>Shelf {queue.locationCode ?? '(not scanned)'}</Title>
        {queue.items.map((entry) => (
          <View key={entry.code} style={{ gap: 4, borderTopWidth: 1, borderColor: colors.border, paddingTop: 8 }}>
            <Text style={{ fontWeight: '500' }}>{nameFor(entry.code)}</Text>
            {isSerialised(entry.code) ? (
              <Muted>Serialised: counted by unit labels ({queue.assets.length} units scanned in total).</Muted>
            ) : (
              <Field label="Counted" value={entry.counted ?? ''} keyboardType="decimal-pad" onChangeText={(value) => update(setCount(queue, entry.code, value || null))} />
            )}
            <Pressable accessibilityRole="button" onPress={() => update(removeCode(queue, entry.code))}>
              <Text style={{ color: colors.danger }}>Remove</Text>
            </Pressable>
          </View>
        ))}
        {queue.assets.length > 0 ? <Muted>Units scanned: {queue.assets.map((code) => code.slice(6)).join(', ')}</Muted> : null}
        {isEmpty(queue) ? <Muted>Nothing counted yet.</Muted> : null}
        <Field label="Notes (optional)" value={queue.notes} onChangeText={(notes) => update({ ...queue, notes })} maxLength={500} />
      </Card>
      <Button
        label={online ? 'Upload as draft' : 'Upload (needs connection)'}
        busy={uploading}
        disabled={!canMutate(online) || isEmpty(queue)}
        onPress={() => void upload()}
      />
      <Button label="Discard audit" tone="danger" disabled={isEmpty(queue) && !queue.locationCode} onPress={discard} />
    </Screen>
  );
}
