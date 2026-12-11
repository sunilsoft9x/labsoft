import { ReactNode } from 'react';
import { ActivityIndicator, Pressable, ScrollView, StyleSheet, Text, TextInput, TextInputProps, View } from 'react-native';
import { SafeAreaView } from 'react-native-safe-area-context';

export const colors = {
  bg: '#f6f7f9',
  card: '#ffffff',
  text: '#1d2430',
  muted: '#5b6573',
  primary: '#1f5fbf',
  danger: '#b3261e',
  warn: '#8a5a00',
  ok: '#1e7d3a',
  border: '#d7dce3',
};

export function Screen({ children, scroll = true }: { children: ReactNode; scroll?: boolean }) {
  return (
    <SafeAreaView style={styles.screen} edges={['bottom', 'left', 'right']}>
      {scroll ? <ScrollView contentContainerStyle={styles.content} keyboardShouldPersistTaps="handled">{children}</ScrollView> : <View style={[styles.content, { flex: 1 }]}>{children}</View>}
    </SafeAreaView>
  );
}

export function Title({ children }: { children: ReactNode }) {
  return <Text style={styles.title} accessibilityRole="header">{children}</Text>;
}

export function Muted({ children }: { children: ReactNode }) {
  return <Text style={styles.muted}>{children}</Text>;
}

export function Card({ children }: { children: ReactNode }) {
  return <View style={styles.card}>{children}</View>;
}

export function Button({
  label,
  onPress,
  disabled,
  busy,
  tone = 'primary',
  hint,
}: {
  label: string;
  onPress: () => void;
  disabled?: boolean;
  busy?: boolean;
  tone?: 'primary' | 'secondary' | 'danger';
  hint?: string;
}) {
  const off = disabled || busy;
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityState={{ disabled: !!off, busy: !!busy }}
      accessibilityHint={hint}
      onPress={onPress}
      disabled={off}
      style={({ pressed }) => [
        styles.button,
        tone === 'secondary' && styles.buttonSecondary,
        tone === 'danger' && styles.buttonDanger,
        off && styles.buttonDisabled,
        pressed && !off && { opacity: 0.85 },
      ]}
    >
      {busy ? (
        <ActivityIndicator color={tone === 'secondary' ? colors.primary : '#fff'} />
      ) : (
        <Text style={[styles.buttonText, tone === 'secondary' && { color: colors.primary }]}>{label}</Text>
      )}
    </Pressable>
  );
}

export function Field(props: TextInputProps & { label: string }) {
  const { label, style, ...rest } = props;
  return (
    <View style={{ gap: 4 }}>
      <Text style={styles.label}>{label}</Text>
      <TextInput accessibilityLabel={label} placeholderTextColor={colors.muted} style={[styles.input, style]} {...rest} />
    </View>
  );
}

export function Banner({ tone, children }: { tone: 'info' | 'warn' | 'error' | 'ok'; children: ReactNode }) {
  const color = { info: colors.primary, warn: colors.warn, error: colors.danger, ok: colors.ok }[tone];
  return (
    <View style={[styles.banner, { borderColor: color }]} accessibilityLiveRegion="polite">
      <Text style={{ color }}>{children}</Text>
    </View>
  );
}

export function OfflineBanner({ online }: { online: boolean }) {
  return online ? null : <Banner tone="warn">Offline: showing saved data. Issue and return need a connection.</Banner>;
}

const styles = StyleSheet.create({
  screen: { flex: 1, backgroundColor: colors.bg },
  content: { padding: 16, gap: 12 },
  title: { fontSize: 20, fontWeight: '600', color: colors.text },
  muted: { color: colors.muted },
  card: { backgroundColor: colors.card, borderRadius: 10, padding: 12, gap: 8, borderWidth: 1, borderColor: colors.border },
  button: { backgroundColor: colors.primary, borderRadius: 8, minHeight: 48, paddingHorizontal: 16, alignItems: 'center', justifyContent: 'center' },
  buttonSecondary: { backgroundColor: '#fff', borderWidth: 1, borderColor: colors.primary },
  buttonDanger: { backgroundColor: colors.danger },
  buttonDisabled: { opacity: 0.45 },
  buttonText: { color: '#fff', fontSize: 16, fontWeight: '600' },
  label: { color: colors.text, fontWeight: '500' },
  input: { backgroundColor: '#fff', borderWidth: 1, borderColor: colors.border, borderRadius: 8, minHeight: 48, paddingHorizontal: 12, fontSize: 16, color: colors.text },
  banner: { borderWidth: 1, borderRadius: 8, padding: 10, backgroundColor: '#fff' },
});
