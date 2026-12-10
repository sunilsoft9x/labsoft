import { File, Paths } from 'expo-file-system';
import { useLocalSearchParams } from 'expo-router';
import * as Sharing from 'expo-sharing';
import { useState } from 'react';
import { Text } from 'react-native';
import { LabelFormat } from '../../src/api/endpoints';
import { Banner, Button, Card, Muted, OfflineBanner, Screen, Title } from '../../src/components/ui';
import { formatApiQuantity } from '../../src/lib/decimal';
import { newIdempotencyKey } from '../../src/lib/ids';
import { useItems } from '../../src/state/labQueries';
import { useSession } from '../../src/state/session';

export default function ItemDetail() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const { api, online } = useSession();
  const items = useItems();
  const item = items.data?.find((candidate) => candidate.id === id);
  const [busy, setBusy] = useState<LabelFormat | null>(null);
  const [error, setError] = useState<string | null>(null);

  if (!item) {
    return (
      <Screen>
        <Muted>{items.isLoading ? 'Loading…' : 'Item not in the saved catalogue.'}</Muted>
      </Screen>
    );
  }

  /** Labels: the server renders the PDF; the share sheet sends it to a printer app or Drive. */
  const shareLabel = async (format: LabelFormat) => {
    setBusy(format);
    setError(null);
    try {
      const pdf = await api.labelsPdf({ itemIds: [item.id], format }, newIdempotencyKey());
      const file = new File(Paths.cache, `label-${item.sku.replace(/[^A-Za-z0-9_-]/g, '_')}-${format}.pdf`);
      if (file.exists) file.delete();
      file.create();
      file.write(pdf);
      await Sharing.shareAsync(file.uri, { mimeType: 'application/pdf', dialogTitle: `Label ${item.sku}`, UTI: 'com.adobe.pdf' });
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(null);
    }
  };

  return (
    <Screen>
      <OfflineBanner online={online} />
      <Card>
        <Title>{item.name}</Title>
        <Muted>{item.sku}</Muted>
        <Text>
          Available {formatApiQuantity(item.availableQty)} of {formatApiQuantity(item.totalQty)} {item.unitCode}
        </Text>
        <Muted>
          {item.kind} · {item.tracking} · {item.category}
          {item.isActive ? '' : ' · inactive'}
        </Muted>
        {item.description ? <Muted>{item.description}</Muted> : null}
      </Card>
      {error ? <Banner tone="error">{error}</Banner> : null}
      <Button label="Share label (50x25 mm)" busy={busy === '50x25'} disabled={!online || busy !== null} onPress={() => void shareLabel('50x25')} />
      <Button label="Share label sheet (A4)" tone="secondary" busy={busy === 'a4'} disabled={!online || busy !== null} onPress={() => void shareLabel('a4')} />
    </Screen>
  );
}
