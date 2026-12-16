import { useEffect, useState, useRef } from 'react';
import { HubConnection, HubConnectionBuilder } from '@microsoft/signalr';
import { useMe } from './useAuth';

const getHubUrl = () => {
  const apiUrl = import.meta.env.VITE_API_URL || '';
  if (apiUrl.startsWith('http')) {
    const url = new URL(apiUrl);
    return `${url.protocol}//${url.host}/hubs/monitoring`;
  }
  return '/hubs/monitoring';
};

interface MonitoringCallbacks {
  onMetricSnapshot?: (databaseId: string, snapshot: any) => void;
  onHostMetricSnapshot?: (snapshot: any) => void;
  onAlert?: (alert: any) => void;
  onServerStatus?: (serverId: string, status: string) => void;
}

export function useMonitoringHub(callbacks: MonitoringCallbacks) {
  const { data: session } = useMe();
  const companyId = session?.company?.id;
  const [isConnected, setIsConnected] = useState(false);
  const connectionRef = useRef<HubConnection | null>(null);

  const callbacksRef = useRef(callbacks);
  useEffect(() => {
    callbacksRef.current = callbacks;
  }, [callbacks]);

  useEffect(() => {
    if (!companyId) return;

    let isMounted = true;
    const hubUrl = getHubUrl();
    const connection = new HubConnectionBuilder()
      .withUrl(hubUrl, { withCredentials: true })
      .withAutomaticReconnect()
      .build();

    connectionRef.current = connection;

    const joinCompanyGroup = () => connection.invoke('JoinCompanyGroup', companyId);

    connection.on('ReceiveMetricSnapshot', (databaseId: string, snapshot: any) => {
      callbacksRef.current.onMetricSnapshot?.(databaseId, snapshot);
    });

    connection.on('ReceiveHostMetricSnapshot', (snapshot: any) => {
      callbacksRef.current.onHostMetricSnapshot?.(snapshot);
    });

    connection.on('ReceiveAlert', (alert: any) => {
      callbacksRef.current.onAlert?.(alert);
    });

    connection.on('ReceiveServerStatus', (serverId: string, status: string) => {
      callbacksRef.current.onServerStatus?.(serverId, status);
    });

    connection.onreconnecting(() => {
      if (isMounted) setIsConnected(false);
    });

    connection.onreconnected(async () => {
      try {
        await joinCompanyGroup();
        if (isMounted) setIsConnected(true);
      } catch (err) {
        console.error('Erro ao entrar novamente no grupo de monitoramento:', err);
      }
    });

    connection.onclose(() => {
      if (isMounted) setIsConnected(false);
    });

    const startConnection = async () => {
      try {
        await connection.start();
        await joinCompanyGroup();
        if (isMounted) setIsConnected(true);
      } catch (err) {
        if (!isMounted) return;
        console.error('Erro ao conectar ao SignalR MonitoringHub:', err);
      }
    };

    startConnection();

    return () => {
      isMounted = false;
      if (connection.state === 'Connected') {
        connection.invoke('LeaveCompanyGroup', companyId)
          .catch(err => console.error('Erro ao sair do grupo de monitoramento:', err))
          .finally(() => {
            connection.stop();
          });
      } else if (connection.state !== 'Disconnected') {
        connection.stop();
      }
      setIsConnected(false);
      connectionRef.current = null;
    };
  }, [companyId]);

  return { isConnected };
}
