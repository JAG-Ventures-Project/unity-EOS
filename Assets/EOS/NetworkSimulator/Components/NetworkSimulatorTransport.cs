using System;
using Mirror;
using UnityEngine;
using UnityEngine.Assertions;

namespace NetworkSimulator
{
    // Mirror Transport middleware wrapping EosTransport (or any Transport)
    // to intercept Uplink & Downlink traffic through NetworkSimulationController with zero-closure callbacks.
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-5)]
    public sealed class NetworkSimulatorTransport : Transport, PortTransport
    {
        private const int ClientRouteId = -1;

        [SerializeField] private Transport wrappedTransport;

        private NetworkSimulationController _controller;
        private Action<int, ArraySegment<byte>, int> _deliverUplinkDelegate;
        private Action<int, ArraySegment<byte>, int> _deliverDownlinkDelegate;
        private bool _wasConnectedBeforeSimDisconnect;
        private string _lastClientAddress = string.Empty;

        public Transport WrappedTransport => wrappedTransport;

        public ushort Port
        {
            get => wrappedTransport is PortTransport port ? port.Port : (ushort)0;
            set
            {
                if (wrappedTransport is PortTransport port)
                {
                    port.Port = value;
                }
            }
        }

#if UNITY_EDITOR
        private void OnValidate()
        {

            if (UnityEditor.EditorUtility.IsPersistent(this))
            {
                return;
            }

            TryGetComponent(out wrappedTransport);
            if (wrappedTransport == null)
            {
                Debug.LogWarning("[NetworkSimulatorTransport] Assign an underlying Transport (e.g. EosTransport).", this);
            }
            else if (wrappedTransport == this)
            {
                Debug.LogWarning("[NetworkSimulatorTransport] NetworkSimulatorTransport cannot wrap itself.", this);
            }
        }
#endif

        internal void AttachController(NetworkSimulationController controller)
        {
#if UNITY_EDITOR
            if (controller == null)
                Debug.LogWarning("[NetworkSimulatorTransport] NetworkSimulationController must not be null.", this);
#endif
            _controller = controller;
        }

        private void Awake()
        {
            _deliverUplinkDelegate = DeliverUplink;
            _deliverDownlinkDelegate = DeliverDownlink;
        }

        private void OnEnable()
        {
            wrappedTransport.enabled = true;
        }

        private void OnDisable()
        {
            wrappedTransport.enabled = false;
        }

        public override bool Available() => wrappedTransport.Available();
        public override bool IsEncrypted => wrappedTransport.IsEncrypted;
        public override string EncryptionCipher => wrappedTransport.EncryptionCipher;

        // Client //////////////////////////////////////////////////////////////
        public override bool ClientConnected() =>
            !_controller.IsSimulatedDisconnected && wrappedTransport.ClientConnected();

        public override void ClientConnect(string address)
        {
            _lastClientAddress = address;
            BindWrappedClientCallbacks();
            wrappedTransport.ClientConnect(address);
        }

        public override void ClientConnect(Uri uri)
        {
            _lastClientAddress = uri.Host;
            BindWrappedClientCallbacks();
            wrappedTransport.ClientConnect(uri);
        }

        public override void ClientSend(ArraySegment<byte> segment, int channelId = Channels.Reliable)
        {
            _controller.ProcessUplink(
                ClientRouteId,
                segment,
                channelId,
                Time.unscaledTimeAsDouble,
                wrappedTransport.GetMaxPacketSize(channelId),
                _deliverUplinkDelegate);
        }

        public override void ClientDisconnect()
        {
            _controller?.ClearQueues();
            wrappedTransport.ClientDisconnect();
        }

        // Server //////////////////////////////////////////////////////////////
        public override Uri ServerUri() => wrappedTransport.ServerUri();
        public override bool ServerActive() => wrappedTransport.ServerActive();
        public override string ServerGetClientAddress(int connectionId) => wrappedTransport.ServerGetClientAddress(connectionId);
        public override void ServerDisconnect(int connectionId) => wrappedTransport.ServerDisconnect(connectionId);

        public override void ServerStart()
        {
            BindWrappedServerCallbacks();
            wrappedTransport.ServerStart();
        }

        public override void ServerSend(int connectionId, ArraySegment<byte> segment, int channelId = Channels.Reliable)
        {
            _controller.ProcessUplink(
                connectionId,
                segment,
                channelId,
                Time.unscaledTimeAsDouble,
                wrappedTransport.GetMaxPacketSize(channelId),
                _deliverUplinkDelegate);
        }

        public override void ServerStop()
        {
            _controller?.ClearQueues();
            wrappedTransport.ServerStop();
        }

        // Simulated Disconnect / Reconnect ////////////////////////////////////
        internal void ApplySimulatedDisconnect()
        {
            _wasConnectedBeforeSimDisconnect = wrappedTransport.ClientConnected();
            if (_wasConnectedBeforeSimDisconnect)
            {
                OnClientDisconnected?.Invoke();
            }
        }

        internal void ApplySimulatedReconnect()
        {
            if (_wasConnectedBeforeSimDisconnect && !string.IsNullOrEmpty(_lastClientAddress) && !wrappedTransport.ClientConnected())
            {
                ClientConnect(_lastClientAddress);
            }
            _wasConnectedBeforeSimDisconnect = false;
        }

        // Updates /////////////////////////////////////////////////////////////
        public override void ClientEarlyUpdate()
        {
            wrappedTransport.ClientEarlyUpdate();
            _controller.FlushDownlink(Time.unscaledTimeAsDouble, _deliverDownlinkDelegate);
        }

        public override void ServerEarlyUpdate()
        {
            wrappedTransport.ServerEarlyUpdate();
            _controller.FlushDownlink(Time.unscaledTimeAsDouble, _deliverDownlinkDelegate);
        }

        public override void ClientLateUpdate()
        {
            _controller.FlushUplink(Time.unscaledTimeAsDouble, _deliverUplinkDelegate);
            wrappedTransport.ClientLateUpdate();
        }

        public override void ServerLateUpdate()
        {
            _controller.FlushUplink(Time.unscaledTimeAsDouble, _deliverUplinkDelegate);
            wrappedTransport.ServerLateUpdate();
        }

        public override int GetBatchThreshold(int channelId = Channels.Reliable) =>
            wrappedTransport.GetBatchThreshold(channelId);

        public override int GetMaxPacketSize(int channelId = Channels.Reliable) =>
            wrappedTransport.GetMaxPacketSize(channelId);

        public override void Shutdown()
        {
            _controller?.Shutdown();
            wrappedTransport.Shutdown();
        }

        // Named Callbacks (Zero Closure Allocation) ///////////////////////////
        private void BindWrappedClientCallbacks()
        {
            wrappedTransport.OnClientConnected = HandleWrappedClientConnected;
            wrappedTransport.OnClientDataReceived = HandleWrappedClientDataReceived;
            wrappedTransport.OnClientDataSent = HandleWrappedClientDataSent;
            wrappedTransport.OnClientError = HandleWrappedClientError;
            wrappedTransport.OnClientTransportException = HandleWrappedClientException;
            wrappedTransport.OnClientDisconnected = HandleWrappedClientDisconnected;
        }

        private void BindWrappedServerCallbacks()
        {
#pragma warning disable CS0618
            wrappedTransport.OnServerConnected = HandleWrappedServerConnected;
#pragma warning restore CS0618
            wrappedTransport.OnServerConnectedWithAddress = HandleWrappedServerConnectedWithAddress;
            wrappedTransport.OnServerDataReceived = HandleWrappedServerDataReceived;
            wrappedTransport.OnServerDataSent = HandleWrappedServerDataSent;
            wrappedTransport.OnServerError = HandleWrappedServerError;
            wrappedTransport.OnServerTransportException = HandleWrappedServerException;
            wrappedTransport.OnServerDisconnected = HandleWrappedServerDisconnected;
        }

        private void HandleWrappedClientConnected() => OnClientConnected?.Invoke();

        private void HandleWrappedClientDataReceived(ArraySegment<byte> segment, int channelId)
        {
            _controller.ProcessDownlink(
                ClientRouteId,
                segment,
                channelId,
                Time.unscaledTimeAsDouble,
                _deliverDownlinkDelegate);
        }

        private void HandleWrappedClientDataSent(ArraySegment<byte> segment, int channelId) => OnClientDataSent?.Invoke(segment, channelId);
        private void HandleWrappedClientError(TransportError error, string reason) => OnClientError?.Invoke(error, reason);
        private void HandleWrappedClientException(Exception ex) => OnClientTransportException?.Invoke(ex);
        private void HandleWrappedClientDisconnected() => OnClientDisconnected?.Invoke();

        private void HandleWrappedServerConnected(int connectionId)
        {
#pragma warning disable CS0618
            OnServerConnected?.Invoke(connectionId);
#pragma warning restore CS0618
        }

        private void HandleWrappedServerConnectedWithAddress(int connectionId, string address) =>
            OnServerConnectedWithAddress?.Invoke(connectionId, address);

        private void HandleWrappedServerDataSent(int connectionId, ArraySegment<byte> segment, int channelId) =>
            OnServerDataSent?.Invoke(connectionId, segment, channelId);

        private void HandleWrappedServerError(int connectionId, TransportError error, string reason) =>
            OnServerError?.Invoke(connectionId, error, reason);

        private void HandleWrappedServerException(int connectionId, Exception ex) =>
            OnServerTransportException?.Invoke(connectionId, ex);

        private void HandleWrappedServerDisconnected(int connectionId) =>
            OnServerDisconnected?.Invoke(connectionId);

        private void HandleWrappedServerDataReceived(int connectionId, ArraySegment<byte> segment, int channelId)
        {
            _controller.ProcessDownlink(
                connectionId,
                segment,
                channelId,
                Time.unscaledTimeAsDouble,
                _deliverDownlinkDelegate);
        }

        private void DeliverUplink(int connectionId, ArraySegment<byte> segment, int channelId)
        {
            if (connectionId == ClientRouteId)
            {
                wrappedTransport.ClientSend(segment, channelId);
                OnClientDataSent?.Invoke(segment, channelId);
            }
            else
            {
                wrappedTransport.ServerSend(connectionId, segment, channelId);
                OnServerDataSent?.Invoke(connectionId, segment, channelId);
            }
        }

        private void DeliverDownlink(int connectionId, ArraySegment<byte> segment, int channelId)
        {
            if (connectionId == ClientRouteId)
            {
                OnClientDataReceived?.Invoke(segment, channelId);
            }
            else
            {
                OnServerDataReceived?.Invoke(connectionId, segment, channelId);
            }
        }
    }
}
