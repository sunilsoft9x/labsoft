import { CameraView, useCameraPermissions } from 'expo-camera';
import * as Haptics from 'expo-haptics';
import { useMemo } from 'react';
import { StyleSheet, Text, View } from 'react-native';
import { createScanGate } from '../lib/scanGate';
import { Button, Muted } from './ui';

/** QR for LabSoft labels, Code-128 / Code-39 for labels and student ID cards (Guide 6.5). */
const BARCODE_TYPES = ['qr', 'code128', 'code39'] as const;

export function Scanner({ onScan, paused, height = 260 }: { onScan: (code: string) => void; paused?: boolean; height?: number }) {
  const [permission, requestPermission] = useCameraPermissions();
  const gate = useMemo(() => createScanGate(), []);

  if (!permission) {
    return <View style={[styles.box, { height }]} />;
  }
  if (!permission.granted) {
    return (
      <View style={[styles.box, styles.center, { height }]}>
        <Muted>The camera reads labels and ID cards. Nothing is recorded.</Muted>
        <Button label="Allow camera" onPress={() => void requestPermission()} />
      </View>
    );
  }
  return (
    <View style={[styles.box, { height }]}>
      <CameraView
        style={StyleSheet.absoluteFill}
        facing="back"
        barcodeScannerSettings={{ barcodeTypes: [...BARCODE_TYPES] }}
        onBarcodeScanned={
          paused
            ? undefined
            : ({ data }) => {
                const code = data.trim();
                if (!code || !gate(code)) return;
                void Haptics.notificationAsync(Haptics.NotificationFeedbackType.Success);
                onScan(code);
              }
        }
      />
      {paused ? (
        <View style={[StyleSheet.absoluteFill, styles.center, styles.paused]}>
          <Text style={{ color: '#fff' }}>Paused</Text>
        </View>
      ) : null}
    </View>
  );
}

const styles = StyleSheet.create({
  box: { borderRadius: 12, overflow: 'hidden', backgroundColor: '#000' },
  center: { alignItems: 'center', justifyContent: 'center', gap: 12, padding: 16, backgroundColor: '#eef1f5' },
  paused: { backgroundColor: 'rgba(0,0,0,0.55)' },
});
