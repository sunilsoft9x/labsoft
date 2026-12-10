import { router } from 'expo-router';
import { useState } from 'react';
import { Pressable, Text, View } from 'react-native';
import { ApiError, ScanResult } from '../src/api/types';
import { Scanner } from '../src/components/Scanner';
import { Banner, Button, Card, colors, Muted, OfflineBanner, Screen, Title } from '../src/components/ui';
import { formatApiQuantity } from '../src/lib/decimal';
import { can, PERMS } from '../src/lib/rules';
import { useItems } from '../src/state/labQueries';
import { useSession } from '../src/state/session';

export default function Hub() {
  const { me, lab, selectLab, api, online, signOut } = useSession();
  const items = useItems();
  const [result, setResult] = useState<ScanResult | null>(null);
  const [error, setError] = useState<string | null>(null);

  if (!me) {
    return (
      <Screen>
        <Muted>Loading your profile…</Muted>
        <OfflineBanner online={online} />
      </Screen>
    );
  }

  if (!lab) {
    return (
      <Screen>
        <Title>Choose your lab</Title>
        {me.labs.length === 0 ? <Banner tone="warn">You have no lab role yet. Ask your Lab Incharge.</Banner> : null}
        {me.labs.map((candidate) => (
          <Button key={candidate.id} label={candidate.name} tone="secondary" onPress={() => selectLab(candidate.id)} />
        ))}
        <Button label="Sign out" tone="secondary" onPress={() => void signOut()} />
      </Screen>
    );
  }

  const onScan = async (code: string) => {
    setError(null);
    if (!online) {
      // Offline: only item labels can be resolved, from the saved catalogue.
      const sku = code.startsWith('LS1:I:') ? code.slice(6) : null;
      const item = sku ? items.data?.find((candidate) => candidate.sku === sku) : undefined;
      if (item) setResult({ type: 'item', item });
      else setError('Offline: only item labels from the saved catalogue can be looked up.');
      return;
    }
    try {
      setResult(await api.scan(lab.id, code));
    } catch (err) {
      setResult(null);
      setError(err instanceof ApiError && err.status === 404 ? `Not found in ${lab.name}: ${code}` : (err as Error).message);
    }
  };

  return (
    <Screen>
      <OfflineBanner online={online} />
      <Pressable onPress={() => me.labs.length > 1 && selectLab('')} accessibilityRole="button" accessibilityHint="Change lab">
        <Text style={{ color: colors.muted }}>
          {me.name} · {lab.name}
          {me.labs.length > 1 ? ' (change)' : ''}
        </Text>
      </Pressable>
      <Scanner onScan={(code) => void onScan(code)} />
      {error ? <Banner tone="error">{error}</Banner> : null}
      {result ? <ScanCard result={result} /> : <Muted>Scan an item, unit, shelf or student ID card.</Muted>}
      <View style={{ gap: 8 }}>
        {can(me, lab, PERMS.issue) ? <Button label="Express issue" onPress={() => router.push('/issue')} /> : null}
        {can(me, lab, PERMS.return) ? <Button label="Return / settle" onPress={() => router.push('/returns')} /> : null}
        {can(me, lab, PERMS.audit) ? <Button label="Shelf audit" tone="secondary" onPress={() => router.push('/audit')} /> : null}
        <Button label="Item lookup" tone="secondary" onPress={() => router.push('/items')} />
        <Button label="Sign out" tone="secondary" onPress={() => void signOut()} />
      </View>
    </Screen>
  );
}

function ScanCard({ result }: { result: ScanResult }) {
  switch (result.type) {
    case 'item':
      return (
        <Card>
          <Text style={{ fontWeight: '600' }}>{result.item.name}</Text>
          <Muted>
            {result.item.sku} · available {formatApiQuantity(result.item.availableQty)} of {formatApiQuantity(result.item.totalQty)}{' '}
            {result.item.unitCode}
          </Muted>
          <Button label="Open item" tone="secondary" onPress={() => router.push(`/items/${result.item.id}`)} />
        </Card>
      );
    case 'asset':
      return (
        <Card>
          <Text style={{ fontWeight: '600' }}>{result.assetUnit.itemName}</Text>
          <Muted>
            Unit {result.assetUnit.assetTag} · {result.assetUnit.status}
          </Muted>
          <Button label="Open item" tone="secondary" onPress={() => router.push(`/items/${result.assetUnit.itemId}`)} />
        </Card>
      );
    case 'location':
      return (
        <Card>
          <Text style={{ fontWeight: '600' }}>
            {result.location.level} {result.location.code}
          </Text>
          {result.location.description ? <Muted>{result.location.description}</Muted> : null}
        </Card>
      );
    case 'student':
      return (
        <Card>
          <Text style={{ fontWeight: '600' }}>{result.student.fullName}</Text>
          <Muted>
            {result.student.rollNo} · {result.student.program} {result.student.batch}
          </Muted>
          <Button label="Issue to student" onPress={() => router.push({ pathname: '/issue', params: { roll: result.student.rollNo, via: 'scan' } })} />
          <Button label="Returns for student" tone="secondary" onPress={() => router.push({ pathname: '/returns', params: { roll: result.student.rollNo } })} />
        </Card>
      );
  }
}
