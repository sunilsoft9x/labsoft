import { useMutation } from '@tanstack/react-query';
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { Pressable, Text, View } from 'react-native';
import { ApiError, IdentificationMethod, IssueResult, StudentLookup } from '../src/api/types';
import { Scanner } from '../src/components/Scanner';
import { Banner, Button, Card, colors, Field, Muted, OfflineBanner, Screen, Title } from '../src/components/ui';
import { addAsset, addItem, BasketLine, basketErrors, removeLine, setQty, toIssueLines } from '../src/lib/basket';
import { newIdempotencyKey } from '../src/lib/ids';
import { can, canMutate, holdsMessage, isRollNumber, PERMS } from '../src/lib/rules';
import { useCourses, useFractionUnits } from '../src/state/labQueries';
import { useSession } from '../src/state/session';

export default function ExpressIssue() {
  const params = useLocalSearchParams<{ roll?: string; via?: string }>();
  const { api, me, lab, online } = useSession();
  const courses = useCourses();
  const fractionUnits = useFractionUnits();

  const [student, setStudent] = useState<StudentLookup | null>(null);
  const [method, setMethod] = useState<IdentificationMethod>('IdCardScan');
  const [roll, setRoll] = useState('');
  const [basket, setBasket] = useState<BasketLine[]>([]);
  const [courseId, setCourseId] = useState<string | null>(null);
  const [duration, setDuration] = useState('');
  const [purpose, setPurpose] = useState('');
  const [message, setMessage] = useState<{ tone: 'error' | 'warn' | 'ok'; text: string } | null>(null);
  const [done, setDone] = useState<IssueResult | null>(null);
  // Created when the student is confirmed; a retry after a network error reuses it.
  const idempotencyKey = useRef<string | null>(null);

  const findStudent = async (value: string, how: IdentificationMethod) => {
    setMessage(null);
    if (!isRollNumber(value)) {
      setMessage({ tone: 'error', text: 'A roll number has 10 digits.' });
      return;
    }
    try {
      const found = await api.lookupStudent(value.trim());
      setStudent(found);
      setMethod(how);
      setBasket([]);
      setDone(null);
      idempotencyKey.current = newIdempotencyKey();
    } catch (err) {
      setMessage({ tone: 'error', text: err instanceof ApiError && err.status === 404 ? 'No active student with that roll number.' : (err as Error).message });
    }
  };

  useEffect(() => {
    if (params.roll && online) void findStudent(params.roll, params.via === 'scan' ? 'IdCardScan' : 'RollNoTyped');
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [params.roll]);

  const issue = useMutation({
    mutationFn: () =>
      api.createHourlyIssue(
        lab!.id,
        {
          studentId: student!.id,
          courseId,
          identificationMethod: method,
          durationMinutes: duration.trim() ? Number(duration) : null,
          purpose: purpose.trim() || null,
          lines: toIssueLines(basket),
        },
        idempotencyKey.current!,
      ),
    onSuccess: (result) => {
      setDone(result);
      setBasket([]);
      setStudent(null);
      setPurpose('');
      idempotencyKey.current = null;
      setMessage(null);
    },
    onError: (err) => {
      // The server answered (4xx): this attempt is settled, so a corrected basket is a new action.
      // A network error keeps the key, so pressing Issue again cannot issue twice.
      if (err instanceof ApiError && err.status < 500) idempotencyKey.current = newIdempotencyKey();
      setMessage({ tone: 'error', text: (err as Error).message });
    },
  });

  if (!lab || !can(me, lab, PERMS.issue)) {
    return (
      <Screen>
        <Banner tone="error">You cannot issue in this lab.</Banner>
      </Screen>
    );
  }

  const onScan = async (code: string) => {
    if (!online) return;
    if (!student) {
      if (isRollNumber(code)) await findStudent(code, 'IdCardScan');
      else setMessage({ tone: 'warn', text: 'Scan the student ID card first.' });
      return;
    }
    try {
      const result = await api.scan(lab.id, code);
      const next =
        result.type === 'item'
          ? addItem(basket, result.item)
          : result.type === 'asset'
            ? addAsset(basket, result.assetUnit)
            : { basket, message: 'That is not an item or unit label.' };
      setBasket(next.basket);
      setMessage(next.message ? { tone: 'warn', text: next.message } : null);
    } catch (err) {
      setMessage({ tone: 'error', text: err instanceof ApiError && err.status === 404 ? `Not found: ${code}` : (err as Error).message });
    }
  };

  const hold = student ? holdsMessage(student) : null;
  const errors = basketErrors(basket, fractionUnits);
  const durationOk = duration.trim() === '' || /^\d{1,4}$/.test(duration.trim());

  return (
    <Screen>
      <OfflineBanner online={online} />
      {done ? (
        <Banner tone="ok">
          Issued #{done.referenceNumber}. Due {new Date(done.dueAt).toLocaleString()}. The student gets a receipt by email.
        </Banner>
      ) : null}
      <Scanner onScan={(code) => void onScan(code)} paused={!online || issue.isPending} height={220} />
      {message ? <Banner tone={message.tone}>{message.text}</Banner> : null}

      {!student ? (
        <Card>
          <Title>Student</Title>
          <Muted>Scan the ID card, or type the roll number.</Muted>
          <Field label="Roll number" value={roll} onChangeText={setRoll} keyboardType="number-pad" maxLength={10} />
          <Button label="Find student" disabled={!online} onPress={() => void findStudent(roll, 'RollNoTyped')} />
        </Card>
      ) : (
        <Card>
          <Text style={{ fontWeight: '600' }}>{student.fullName}</Text>
          <Muted>
            {student.rollNo} · {student.program} {student.batch} · {method === 'IdCardScan' ? 'ID card scanned' : 'roll typed'}
          </Muted>
          {hold ? <Banner tone="error">{hold}</Banner> : null}
          {student.openIssues.length > 0 ? <Muted>{student.openIssues.length} open issue(s) already.</Muted> : null}
          <Button label="Change student" tone="secondary" onPress={() => setStudent(null)} />
        </Card>
      )}

      {student ? (
        <Card>
          <Title>Basket</Title>
          {basket.length === 0 ? <Muted>Scan item and unit labels.</Muted> : null}
          {basket.map((line, index) => (
            <View key={line.kind === 'bulk' ? line.item.id : line.asset.id} style={{ gap: 4, borderTopWidth: index ? 1 : 0, borderColor: colors.border, paddingTop: index ? 8 : 0 }}>
              <Text style={{ fontWeight: '500' }}>{line.kind === 'bulk' ? line.item.name : `${line.asset.itemName} · ${line.asset.assetTag}`}</Text>
              {line.kind === 'bulk' ? (
                <Field
                  label={`Quantity (${line.item.unitCode})`}
                  value={line.qty}
                  keyboardType="decimal-pad"
                  onChangeText={(value) => setBasket(setQty(basket, line.item.id, value))}
                />
              ) : null}
              <Pressable accessibilityRole="button" onPress={() => setBasket(removeLine(basket, index))}>
                <Text style={{ color: colors.danger }}>Remove</Text>
              </Pressable>
            </View>
          ))}
        </Card>
      ) : null}

      {student ? (
        <Card>
          <Title>Details</Title>
          {(courses.data ?? []).length > 0 ? (
            <View style={{ gap: 6 }}>
              <Muted>Course</Muted>
              {(courses.data ?? []).map((course) => (
                <Button
                  key={course.courseId}
                  tone={courseId === course.courseId ? 'primary' : 'secondary'}
                  label={`${course.courseCode ?? ''} ${course.courseName ?? ''}`.trim() || course.courseId}
                  onPress={() => setCourseId(courseId === course.courseId ? null : course.courseId)}
                />
              ))}
            </View>
          ) : null}
          <Field label="Duration in minutes (blank = lab default)" value={duration} onChangeText={setDuration} keyboardType="number-pad" />
          <Field label="Purpose (optional)" value={purpose} onChangeText={setPurpose} maxLength={200} />
        </Card>
      ) : null}

      {student ? (
        <Button
          label={online ? 'Issue' : 'Issue (needs connection)'}
          busy={issue.isPending}
          disabled={!canMutate(online) || !!hold || errors.length > 0 || !durationOk}
          hint={errors[0]}
          onPress={() => issue.mutate()}
        />
      ) : null}
      {student && errors.length > 0 && basket.length > 0 ? <Muted>{errors[0]}</Muted> : null}
    </Screen>
  );
}
