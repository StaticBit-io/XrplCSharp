import subprocess, sys, re, glob, os
C='Xrpl.Core/Client/LedgerConnection.cs'; A='Xrpl.Core/Client/LedgerConnection.Admission.cs'
S='Xrpl.Core/Client/ConnectionSession.cs'; R='Xrpl.Core/Client/LedgerRequestManager.Contract.cs'
M=[
('write not bound to the session',[(C,'if (!IsUsableLocked(target))','if (ws is not { State: WebSocketState.Open })'),(C,'return target.Socket.SendMessageAsync(payload);','return ws.SendMessageAsync(payload);')]),
('an open socket is enough',[(A,'(session is not null && !IsLiveLocked(session))','false')]),
('waiter reads the signal afresh',[(C,'signal ??= _connectionReady;','signal = _connectionReady;')]),
('waiters are only woken',[(A,'WakeConnectionWaiters(verdict.Error);','WakeConnectionWaiters();')]),
('rejection never cleared',[(C,'            _rejected = null;\n','')]),
('rejection not recorded',[(A,'                _rejected = verdict.Error;\n','')]),
('AwaitConnection not rejected',[(A,'                CoreWaiters.RejectAllAwaiting(verdict.Error!);\n','')]),
('marker without its manager',[(R,'ReferenceEquals(_preparing.Manager, this) ? _preparing.SessionId : null','_preparing.SessionId')]),
('no binding after create',[(R,'            request.Entry.SessionId ??= sessionId;\n','')]),
('unbound requests always',[(S,'Interlocked.Exchange(ref _rejectUnbound, null)?.Invoke(error)','_captureUnbound()(error)')]),
('unbound requests never',[(A,'        session.RejectUnbound(error);\n','')]),
('waiters stay after the last attempt',[(C,' or ConnectionStopReason.ReconnectExhausted)',')')]),
('close for good leaves AwaitConnection',[(C,'if (stopReason is ConnectionStopReason.ClosedPermanently or ','if (stopReason is ')]),
('no look at the head of the loop',[(C,'                over = ShouldBeConnected() || _closedForGoodGeneration == generation;\n','                over = false;\n')]),
('frame of any session',[(R,'from != preparedFor','false')]),
('request bound at the write',[(R,'            taskInfo.SessionId = ReferenceEquals(_preparing.Manager, this) ? _preparing.SessionId : null;\n',''),(A,'        SendOrReject(request, target);\n','        request.Entry.SessionId = target.Session?.SessionId;\n        SendOrReject(request, target);\n')]),
('late write failure rejects by id',[(C,'            request.Reject(\n                new Disc','            request.Manager.Reject(request.Id,\n                new Disc')]),
('no time limit',[(A,'Task.Delay(limit, timer.Token)','Task.Delay(-1, timer.Token)')]),
('exception of the step escapes',[(A,'            session.MarkStepReturned();\n            return SessionAdmission.Retry(error.Message);','            throw;')]),
('no second look',[(A,'            if (!IsCurrentLocked(session))\n            {\n                abandoned','            if (false)\n            {\n                abandoned')]),
('token cancelled inline',[(S,'            _admission = AdmissionState.Ended;\n','            _admission = AdmissionState.Ended;\n            _stepCancellation.Cancel();\n')]),
('token cancelled by the admission',[(S,'            _admission = AdmissionState.Admitted;\n','            _admission = AdmissionState.Admitted;\n            _ended.TrySetResult(true);\n')]),
('source disposed with the step',[(S,'public void MarkStepReturned() => _stepReturned.TrySetResult(true);','public void MarkStepReturned() { _stepReturned.TrySetResult(true); _stepCancellation.Dispose(); }')]),
('faulted signal',[(C,'            _completion.TrySetResult(rejection);','            if (rejection is null) { _completion.TrySetResult(null); } else { _completion.TrySetException(rejection); }')]),
('answers nobody awaits',[(A,'                failed => failed.Exception,','                failed => 0,')]),
('credentials in the step',[(A,'credentials: null, cancellationToken','CoreGetAdminCredentials(options), cancellationToken')]),
('credentials as parameters',[(A,'{ "admin_user", "admin_password", "id", "command" }','{ }')]),
('Connected for any session',[(C,'announcingGeneration: openedSession.Generation,\n                onlyWhileLive: openedSession);','announcingGeneration: openedSession.Generation);')]),
('ping timer for any session',[(C,'            if (!IsLiveLocked(session))\n            {\n                return;\n            }\n\n            StopPingTimerSync();','            session = _activeSession;\n            StopPingTimerSync();'),(C,'currentSocket = IsLiveLocked(session) ? session.Socket : null;','currentSocket = ws;')]),
('close does not end the session',[(C,'            closingSession?.End();\n','')]),
('takeover does not end the session',[(C,'            session?.End();\n            if (retire','            if (retire')]),
('close for good not recorded',[(C,'                    _closedForGoodGeneration = closingGeneration;\n','                    _ = closingGeneration;\n')]),
('opened before the admission',[(S,'IsOpened => Volatile.Read(ref _opened) == 1','IsOpened => true')]),
('rejected before announced',[(A,'            SetConnectionState(\n                XrpConnectionState.Disconnected,\n                message: $"The session was refused','            CoreRequests.RejectSession(session.SessionId, error);\n            SetConnectionState(\n                XrpConnectionState.Disconnected,\n                message: $"The session was refused')]),
('any admitted session',[(A,'|| target.Session?.SessionId != sessionId','')]),
('waiting requests released with the socket',[(A,'(session is not null && !IsLiveLocked(session))','false'),(C,'        if (!await AdmitAsync(','        WakeConnectionWaiters();\n        if (!await AdmitAsync(')]),
('attempt held until the verdict',[(C,'            await capturedSocket.Connect();\n','            await capturedSocket.Connect();\n            await capturedSession.Settled;\n'),(C,'            session?.End();\n            if (retire','            if (retire')]),
('loop does not look at a pending session',[(C,'                await WaitForVerdictAsync(ct);\n','')]),
('change of the server not announced',[(C,'        await NotifySessionEndedAsync(takeover.Session, SessionEndReason.ServerChanged, sessionEnded);\n\n        // The handler','        // The handler')]),
('queued sends not refused',[(S,'            Socket?.RefuseMessages();\n','')]),
('close sweeps everything',[(C,'RejectRequestsOf(closingSession, closed);','if (Owns(closingGeneration)) { CoreRequests.RejectAll(closed); }')]),
('request asks twice',[(C,'            terminal = WhyNotToWaitLocked();\n','            terminal = null;\n'),(C,'        if (terminal != null)\n        {\n            throw terminal;\n        }\n\n        var policy','        lock (_transitionLock) { terminal = WhyNotToWaitLocked(); }\n        if (terminal != null)\n        {\n            throw terminal;\n        }\n\n        var policy')]),
('late handler rejects all waiters',[(C,'                if (IsLiveLocked(openedSession))\n','                if (true)\n')]),
('OnConnected for an ended session',[(C,'            if (!IsLive(openedSession))\n','            if (false)\n')]),
('end announced twice',[(S,'Interlocked.Exchange(ref _endNotified, value: 1) == 0','true')]),
('released after OnConnected',[(C,'            WakeConnectionWaiters();\n\n            // The session can','            // The session can')]),
]
def run(*a): return subprocess.run(a,capture_output=True,text=True)
def main():
    if sys.argv[1]=='check':
        for n,es in M:
            for f,a,b in es:
                assert open(f,encoding='utf-8').read().count(a)==1,(n,a)
        print(len(M),'mutants apply'); return
    k,n=int(sys.argv[1]),int(sys.argv[2])
    p='Tests/Xrpl.Tests/Client/ScriptedNode.cs'; t=open(p).read(); open(p,'w').write(t.replace('TimeSpan.FromSeconds(30)','TimeSpan.FromSeconds(6)'))
    for i,(name,es) in enumerate(M):
        if i%n!=k: continue
        saved={f:open(f,encoding='utf-8').read() for f,_,_ in es}
        for f,a,b in es:
            t=open(f,encoding='utf-8').read(); assert t.count(a)==1,(name,a); open(f,'w',encoding='utf-8').write(t.replace(a,b))
        b=run('dotnet','build','Tests/Xrpl.Tests/Xrpl.Tests.csproj','-v','q')
        if b.returncode: print(f'MUTANT {name}: DOES NOT BUILD',[l for l in b.stdout.splitlines() if 'error' in l][:2])
        else:
            o=run('timeout','600','dotnet','test','Tests/Xrpl.Tests/Xrpl.Tests.csproj','--no-build','--filter','FullyQualifiedName~TestUSessionAdmission')
            failed=sorted(set(re.findall(r'^\s*Failed (\S+(?: \([^)]*\))?)',o.stdout,re.M)))
            print(f'MUTANT {name}: {"SURVIVED" if not failed else "killed by"}',', '.join(failed),'' if o.returncode!=124 else '(TIMEOUT)')
        sys.stdout.flush()
        for f,t in saved.items(): open(f,'w',encoding='utf-8').write(t)
main()
