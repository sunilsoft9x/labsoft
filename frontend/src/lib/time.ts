const IST_FORMATTER = new Intl.DateTimeFormat('en-IN', {
  timeZone: 'Asia/Kolkata',
  day: '2-digit',
  month: 'short',
  year: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
  hour12: true,
});

const IST_DATE_FORMATTER = new Intl.DateTimeFormat('en-IN', {
  timeZone: 'Asia/Kolkata',
  day: '2-digit',
  month: 'short',
  year: 'numeric',
});

export function formatIstDateTime(isoUtc: string | null | undefined): string {
  if (!isoUtc) {
    return '—';
  }
  const timestamp = Date.parse(isoUtc);
  if (Number.isNaN(timestamp)) {
    return isoUtc;
  }
  return `${IST_FORMATTER.format(new Date(timestamp))} IST`;
}

export function formatIstDate(isoDate: string | null | undefined): string {
  if (!isoDate) {
    return '—';
  }
  const timestamp = Date.parse(isoDate);
  if (Number.isNaN(timestamp)) {
    return isoDate;
  }
  return IST_DATE_FORMATTER.format(new Date(timestamp));
}

export interface DueCountdown {
  label: string;
  isOverdue: boolean;
  isDueSoon: boolean;
}

function formatDuration(absMs: number): string {
  const totalSeconds = Math.floor(absMs / 1000);
  if (totalSeconds < 60) {
    return `${totalSeconds}s`;
  }
  const totalMinutes = Math.floor(totalSeconds / 60);
  const seconds = totalSeconds % 60;
  if (totalMinutes < 60) {
    return `${totalMinutes}m ${seconds}s`;
  }
  const totalHours = Math.floor(totalMinutes / 60);
  const minutes = totalMinutes % 60;
  if (totalHours < 24) {
    return `${totalHours}h ${minutes}m`;
  }
  const days = Math.floor(totalHours / 24);
  const hours = totalHours % 24;
  return `${days}d ${hours}h`;
}

export function formatDueCountdown(
  dueIsoUtc: string | null | undefined,
  nowMs: number = Date.now(),
): DueCountdown {
  if (!dueIsoUtc) {
    return { label: '—', isOverdue: false, isDueSoon: false };
  }
  const dueMs = Date.parse(dueIsoUtc);
  if (Number.isNaN(dueMs)) {
    return { label: '—', isOverdue: false, isDueSoon: false };
  }

  const diffMs = dueMs - nowMs;
  if (diffMs < 0) {
    return {
      label: `Overdue by ${formatDuration(-diffMs)}`,
      isOverdue: true,
      isDueSoon: false,
    };
  }

  return {
    label: `Due in ${formatDuration(diffMs)}`,
    isOverdue: false,
    isDueSoon: diffMs <= 30 * 60 * 1000,
  };
}
