import { router } from 'expo-router';
import { useMemo, useState } from 'react';
import { Pressable, Text } from 'react-native';
import { Banner, Card, Field, Muted, OfflineBanner, Screen } from '../../src/components/ui';
import { formatApiQuantity } from '../../src/lib/decimal';
import { useItems } from '../../src/state/labQueries';
import { useSession } from '../../src/state/session';

export default function ItemLookup() {
  const { online, lab } = useSession();
  const items = useItems();
  const [search, setSearch] = useState('');
  const matches = useMemo(() => {
    const term = search.trim().toLowerCase();
    const list = items.data ?? [];
    return (term ? list.filter((item) => item.name.toLowerCase().includes(term) || item.sku.toLowerCase().includes(term)) : list).slice(0, 50);
  }, [items.data, search]);

  return (
    <Screen>
      <OfflineBanner online={online} />
      <Field label={`Search ${lab?.name ?? ''}`} value={search} onChangeText={setSearch} autoCorrect={false} placeholder="Name or SKU" />
      {items.error && !items.data ? <Banner tone="error">{(items.error as Error).message}</Banner> : null}
      {items.isLoading ? <Muted>Loading catalogue…</Muted> : null}
      {items.dataUpdatedAt ? <Muted>Catalogue saved {new Date(items.dataUpdatedAt).toLocaleString()}</Muted> : null}
      {matches.map((item) => (
        <Pressable key={item.id} accessibilityRole="button" onPress={() => router.push(`/items/${item.id}`)}>
          <Card>
            <Text style={{ fontWeight: '600' }}>{item.name}</Text>
            <Muted>
              {item.sku} · {formatApiQuantity(item.availableQty)} / {formatApiQuantity(item.totalQty)} {item.unitCode}
              {item.isActive ? '' : ' · inactive'}
            </Muted>
          </Card>
        </Pressable>
      ))}
    </Screen>
  );
}
