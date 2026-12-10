import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { Text, View } from 'react-native';
import { ApiError, LabIssueLine, StudentLookup } from '../src/api/types';
import { Scanner } from '../src/components/Scanner';
import { Banner, Button, Card, colors, Field, Muted, OfflineBanner, Screen, Title } from '../src/components/ui';
import { isValidNonNegativeQuantity, parseQuantityThousandths } from '../src/lib/decimal';
import { newIdempotencyKey } from '../src/lib/ids';
import { can, canMutate, isOpenLine, isRollNumber, outstanding, PERMS } from '../src/lib/rules';
import { useFractionUnits } from '../src/state/labQueries';
import { useSession } from '../src/state/session';

export default function Returns() {
  const params = useLocalSearchParams<{ roll?: string }>();
  const { api, me, lab, online } = useSession();
  const queryClient = useQueryClient();
  const [student, setStudent] = useState<StudentLookup | null>(null);
  const [roll, setRoll] = useState('');
  const [message, setMessage] = useState<{ tone: 'error' | 'ok' | 'warn'; text: string } | null>(null);

  const findStudent = async (value: string) => {
    setMessage(null);
    if (!isRollNumber(value)) {
      setMessage({ tone: 'error', text: 'A roll number has 10 digits.' });
      return;
    }
    try {
      setStudent(await api.lookupStudent(value.trim()));
    } catch (err) {
      setMessage({ tone: 'error', text: err instanceof ApiError && err.status === 404 ? 'No active student with that roll number.' : (err as Error).message });
    }
  };

  useEffect(() => {
    if (params.roll && online) void findStudent(params.roll);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [params.roll]);

  const issues = useQuery({
    queryKey: ['open-issues', lab?.id, student?.id],
    queryFn: () => api.openIssuesForStudent(lab!.id, student!.id),
    enabled: !!lab && !!student,
  });

  if (!lab || !can(me, lab, PERMS.return)) {
    return (
      <Screen>
        <Banner tone="error">You cannot process returns in this lab.</Banner>
      </Screen>
    );
  }

  return (
    <Screen>
      <OfflineBanner online={online} />
      {!student ? (
        <>
          <Scanner onScan={(code) => (isRollNumber(code) ? void findStudent(code) : setMessage({ tone: 'warn', text: 'Scan the student ID card.' }))} paused={!online} height={220} />
          <Card>
            <Field label="Roll number" value={roll} onChangeText={setRoll} keyboardType="number-pad" maxLength={10} />
            <Button label="Find student" disabled={!online} onPress={() => void findStudent(roll)} />
          </Card>
        </>
      ) : (
        <Card>
          <Text style={{ fontWeight: '600' }}>{student.fullName}</Text>
          <Muted>{student.rollNo}</Muted>
          <Button label="Another student" tone="secondary" onPress={() => setStudent(null)} />
        </Card>
      )}
      {message ? <Banner tone={message.tone}>{message.text}</Banner> : null}
      {issues.isLoading ? <Muted>Loading open issues…</Muted> : null}
      {issues.error ? <Banner tone="error">{(issues.error as Error).message}</Banner> : null}
      {student && issues.data && issues.data.length === 0 ? <Muted>No open issues in {lab.name}.</Muted> : null}
      {(issues.data ?? []).map((issue) => (
        <Card key={issue.id}>
          <Title>#{issue.referenceNumber}</Title>
          <Muted>
            {issue.issueType} · due {issue.dueAt ? new Date(issue.dueAt).toLocaleString() : '-'}
          </Muted>
          {issue.lines.filter(isOpenLine).map((line) => (
            <ReturnLine
              key={line.id}
              line={line}
              online={online}
              onDone={(text) => {
                setMessage({ tone: 'ok', text });
                void queryClient.invalidateQueries({ queryKey: ['open-issues', lab.id, student?.id] });
                void queryClient.invalidateQueries({ queryKey: ['items', lab.id] });
              }}
            />
          ))}
        </Card>
      ))}
    </Screen>
  );
}

function ReturnLine({ line, online, onDone }: { line: LabIssueLine; online: boolean; onDone: (text: string) => void }) {
  const { api } = useSession();
  const fractionUnits = useFractionUnits();
  const left = outstanding(line);
  const consumable = line.kind === 'Consumable';
  const [qty, setQty] = useState(consumable ? '' : left);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const key = useRef<string | null>(null);

  const allowsFraction = line.allowsFraction || fractionUnits.has(line.unitCode);
  const qtyT = parseQuantityThousandths(qty);
  const valid =
    isValidNonNegativeQuantity(qty, allowsFraction) && qtyT !== null && qtyT <= (parseQuantityThousandths(left) ?? 0) && (consumable || qtyT > 0);

  const submit = async () => {
    key.current ??= newIdempotencyKey();
    setBusy(true);
    setError(null);
    try {
      await api.returnLine(line.id, Number(qty), key.current);
      key.current = null;
      onDone(consumable ? `Settled ${line.itemName}: ${qty} ${line.unitCode} returned.` : `Returned ${line.itemName}.`);
    } catch (err) {
      if (err instanceof ApiError && err.status < 500) key.current = null;
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <View style={{ gap: 6, borderTopWidth: 1, borderColor: colors.border, paddingTop: 8 }}>
      <Text style={{ fontWeight: '500' }}>
        {line.itemName}
        {line.assetTag ? ` · ${line.assetTag}` : ''}
      </Text>
      <Muted>
        Outstanding {left} {line.unitCode}
        {consumable ? ' · consumable: enter what came back, the rest is recorded as used' : ''}
      </Muted>
      {line.tracking === 'Bulk' ? (
        <Field label={consumable ? `Returned (${line.unitCode})` : `Quantity (${line.unitCode})`} value={qty} onChangeText={setQty} keyboardType="decimal-pad" />
      ) : null}
      {error ? <Banner tone="error">{error}</Banner> : null}
      <Button
        label={consumable ? 'Settle' : 'Return'}
        busy={busy}
        disabled={!canMutate(online) || !valid}
        onPress={() => void submit()}
      />
    </View>
  );
}
