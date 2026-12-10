import { DownloadOutlined } from '@ant-design/icons';
import { Button, message } from 'antd';
import { useState } from 'react';
import { downloadCsv } from './downloadCsv';

/** "Download CSV": the same report, with the same branch and period, as a file. */
export function DownloadCsvButton({
  path,
  params,
  disabled,
}: {
  path: string;
  params: Record<string, string | number | undefined>;
  disabled?: boolean;
}) {
  const [busy, setBusy] = useState(false);
  const [messages, holder] = message.useMessage();
  return (
    <>
      {holder}
      <Button
        icon={<DownloadOutlined />}
        loading={busy}
        disabled={disabled}
        onClick={() => {
          setBusy(true);
          downloadCsv(path, params)
            .catch(() => void messages.error('The CSV could not be downloaded. Try again.'))
            .finally(() => setBusy(false));
        }}
      >
        Download CSV
      </Button>
    </>
  );
}
