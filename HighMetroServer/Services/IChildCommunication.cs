using System;
using System.Threading.Tasks;

namespace HighMetroServer.Services;

public interface IChildCommunication
{
    Task<bool> SendMessage(byte[] content,int length);
    void CloseClient();
    bool IsStart();
    byte GetClientType();
    int GetHostBh();
    void SetClientType(byte clientType);
    DateTime GetHeartTime();
}