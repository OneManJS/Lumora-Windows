using System.Windows;
using System.Windows.Threading;
using Lumora.Windows.Server;

namespace Lumora.Windows;

public partial class MainWindow
{
    private VisiblePosters? _listArt;
    private bool UseViewport(int count) => _view.Shelf is Shelf.Later or Shelf.Resume || _view.CanFilter && count > 16;

    private void LoadCatalogArt(LibraryClient client, CancellationToken ct)
    {
        _listArt = null;
        if (UseViewport(Cards.Children.Count))
        {
            _listArt = new VisiblePosters(this, client, ct);
            _listArt.Update();
            return;
        }
        _ = LoadPostersAsync(client, Cards.Children.OfType<PosterCard>().Where(c => c.Item.ImageTag != null).ToArray(), ct);
    }

    /// <summary>只为视口与邻近行取图。快速拖动时直接替换未发出的请求，避免旧位置挤占新画面的带宽。</summary>
    private sealed class VisiblePosters(MainWindow window, LibraryClient client, CancellationToken ct)
    {
        private readonly HashSet<PosterCard> _requested = [];
        private readonly Queue<PosterCard> _waiting = [];
        private readonly Queue<PosterCard> _layout = [];
        private bool _scheduled;
        private bool _revealing;
        private int _active;
        private bool Current => !ct.IsCancellationRequested && window._listArt == this;
        private bool Visible => Current && window.Cards.IsVisible && window.ActivePlayer is not { IsDocked: false };

        internal void Update()
        {
            if (_scheduled || !Current) return;
            _scheduled = true;
            _ = window.Dispatcher.InvokeAsync(Rank, DispatcherPriority.Input);
        }

        private void Rank()
        {
            _scheduled = false;
            _waiting.Clear();
            _layout.Clear();
            var scroll = window.ListScroll;
            if (!Visible || scroll.ViewportHeight < 1) return;
            double height = scroll.ViewportHeight;
            var results = new List<(PosterCard Card, double Distance)>();
            foreach (var card in window.Cards.Children.OfType<PosterCard>())
            {
                if (card.ActualHeight < 1 || card.Revealed &&
                    (card.Image.Source != null || card.Item.ImageTag == null || _requested.Contains(card)))
                    continue;
                double y = card.TranslatePoint(new Point(), scroll).Y;
                double distance = Math.Max(0, Math.Max(-y - card.ActualHeight, y - height));
                if (distance < height * .55) results.Add((card, distance));
            }
            foreach (var (card, _) in results.OrderBy(pair => pair.Distance))
            {
                if (!card.Revealed) _layout.Enqueue(card);
                if (card.Item.ImageTag != null && card.Image.Source == null && !_requested.Contains(card))
                    _waiting.Enqueue(card);
            }
            if (!_revealing) LayoutBatch();
            Pump();
        }

        private void LayoutBatch()
        {
            _revealing = false;
            if (!Visible || _scheduled) return;
            for (int i = 0; i < 5 && _layout.TryDequeue(out var card); i++) card.Reveal();
            if (_layout.Count == 0) return;
            _revealing = true;
            _ = window.Dispatcher.InvokeAsync(LayoutBatch, DispatcherPriority.Background);
        }

        private void Pump()
        {
            if (!Visible || _scheduled) return;
            while (_active < 4 && _waiting.TryDequeue(out var card))
            {
                if (card.Image.Source != null || !_requested.Add(card)) continue;
                _active++;
                _ = ReadAsync(card);
            }
        }

        private async Task ReadAsync(PosterCard card)
        {
            var image = await PosterCard.LoadImageAsync(client, card.Item, ct);
            _active--;
            if (!Current) return;
            if (image != null) card.SetPoster(image);
            Pump();
        }
    }
}
