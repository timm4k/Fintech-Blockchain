namespace FintechBlockchain;

public interface IBlockchainStorage
{
    BlockChain Load(Action<long, TimeSpan> reportProgress);
    void Save(BlockChain chain);
}
